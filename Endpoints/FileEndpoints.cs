using Microsoft.AspNetCore.Http.Features;
using YFRemote.Server.Configuration;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Endpoints;

internal static class FileEndpoints
{
    internal static void MapFileEndpoints(this WebApplication app)
    {
        app.MapPost("/files", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Files) is null)
            {
                return;
            }

            var fileTransferOptions = context.RequestServices.GetRequiredService<FileTransferOptions>();

            // Kestrel begrenzt einen Request standardmaessig auf rund 30 MB; ohne diese Anhebung
            // wuerde ein groesserer, aber sonst gueltiger Upload schon vor unserer eigenen Pruefung
            // unten abgewiesen.
            context.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize =
                fileTransferOptions.MaxFileSizeBytes;

            if (context.Request.ContentLength is { } contentLength
                && contentLength > fileTransferOptions.MaxFileSizeBytes)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await context.Response.WriteAsJsonAsync(
                    FileUploadResponse.Fail("File is too large."),
                    context.RequestAborted);
                return;
            }

            if (!context.Request.HasFormContentType)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(
                    FileUploadResponse.Fail("Expected multipart/form-data."),
                    context.RequestAborted);
                return;
            }

            // FormOptions begrenzt jeden Multipart-Abschnitt sonst auf 128 MB - unabhaengig vom Limit oben.
            var form = await context.Request.ReadFormAsync(
                new FormOptions { MultipartBodyLengthLimit = fileTransferOptions.MaxFileSizeBytes },
                context.RequestAborted);
            var file = form.Files.Count > 0 ? form.Files[0] : null;
            if (file is null || file.Length == 0)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(
                    FileUploadResponse.Fail("No file was sent."),
                    context.RequestAborted);
                return;
            }

            var fileTransferService = context.RequestServices.GetRequiredService<FileTransferService>();
            try
            {
                await using var stream = file.OpenReadStream();
                var savedFileName = await fileTransferService.SaveFileAsync(
                    file.FileName,
                    stream,
                    context.RequestAborted);
                await context.Response.WriteAsJsonAsync(
                    FileUploadResponse.Ok(savedFileName),
                    context.RequestAborted);
            }
            catch (FileTooLargeException)
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                await context.Response.WriteAsJsonAsync(
                    FileUploadResponse.Fail("File is too large."),
                    context.RequestAborted);
            }
        });

        // Browser senden bei einem Same-Origin-GET per fetch() keinen Origin - wie bei
        // GET /clipboard/text ist daher das Bearer-Token der eigentliche Schutz.
        app.MapGet("/files/{id:guid}", async (HttpContext context, Guid id) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Files, originOptional: true) is not { } deviceId)
            {
                return Results.Empty;
            }

            var fileOfferService = context.RequestServices.GetRequiredService<FileOfferService>();
            var path = fileOfferService.TryGetPath(id);
            if (path is null || !File.Exists(path))
            {
                return Results.NotFound();
            }

            var fileName = Path.GetFileName(path);
            var deviceName = context.RequestServices.GetRequiredService<PairingService>().GetDeviceName(deviceId);
            app.Logger.LogInformation("Offered file {FileName} sent to paired device {DeviceName}.", fileName, deviceName);
            fileOfferService.NotifyDownloaded(fileName, deviceName);

            context.Response.Headers.CacheControl = "no-store";
            return Results.File(path, "application/octet-stream", fileName);
        });

        // Der Empfangsordner (FileTransfer:TargetDirectory) zum Durchblaettern am Geraet, damit
        // eine Datei vom PC nicht erst am PC angeboten werden muss. Gleiche Pruefung wie
        // GET /files/{id}; braucht das Recht "Dateien".
        app.MapGet("/folder", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Files, originOptional: true) is null)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            var files = context.RequestServices.GetRequiredService<FileTransferService>().ListFiles();
            await context.Response.WriteAsJsonAsync(new { files }, context.RequestAborted);
        });

        // Eine Datei daraus. Jeder Abruf meldet sich wie eine angebotene Datei im Infobereich.
        app.MapGet("/folder/{name}", async (HttpContext context, string name) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Files, originOptional: true) is not { } deviceId)
            {
                return Results.Empty;
            }

            var path = context.RequestServices.GetRequiredService<FileTransferService>().TryGetPath(name);
            if (path is null)
            {
                return Results.NotFound();
            }

            var deviceName = context.RequestServices.GetRequiredService<PairingService>().GetDeviceName(deviceId);
            app.Logger.LogInformation("File {FileName} from the folder sent to paired device {DeviceName}.", name, deviceName);
            context.RequestServices.GetRequiredService<FileOfferService>().NotifyDownloaded(name, deviceName);

            context.Response.Headers.CacheControl = "no-store";
            return Results.File(path, "application/octet-stream", name);
        });
    }
}
