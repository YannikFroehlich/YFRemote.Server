using YFRemote.Server.Configuration;

namespace YFRemote.Server.Services;

public sealed class FileTransferService(FileTransferOptions options, ILogger<FileTransferService> logger)
{
    private const int BufferSize = 81920;

    private const int MaxListedFiles = 200;

    private static readonly EnumerationOptions VisibleFiles = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
    };

    // Meldet den vollen Pfad der gespeicherten Datei.
    public event Action<string>? FileReceived;

    // Die Dateien direkt im Empfangsordner, die neuesten zuerst. Keine Unterordner und keine
    // Verknuepfungen, damit ein Geraet nur liest, was in genau diesem Ordner liegt.
    public IReadOnlyList<FolderFile> ListFiles() =>
        Directory.Exists(options.TargetDirectory)
            ? new DirectoryInfo(options.TargetDirectory)
                .EnumerateFiles("*", VisibleFiles)
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .Take(MaxListedFiles)
                .Select(file => new FolderFile(file.Name, file.Length))
                .ToList()
            : [];

    // Sucht den Namen in der Liste, statt aus ihm einen Pfad zu bauen - so kommt kein "..\" durch.
    public string? TryGetPath(string name) =>
        ListFiles().Any(file => file.Name == name) ? Path.Combine(options.TargetDirectory, name) : null;

    public async Task<string> SaveFileAsync(
        string requestedFileName,
        Stream content,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(options.TargetDirectory);

        var output = CreateUniqueFile(SanitizeFileName(requestedFileName));
        var targetPath = output.Name;

        try
        {
            await using (output)
            {
                await CopyWithLimitAsync(content, output, options.MaxFileSizeBytes, cancellationToken);
            }
        }
        catch
        {
            File.Delete(targetPath);
            throw;
        }

        var savedFileName = Path.GetFileName(targetPath);
        logger.LogInformation("Received file saved as {FileName}.", savedFileName);
        FileReceived?.Invoke(targetPath);

        return savedFileName;
    }

    // Schneidet selbst am letzten '/' oder '\' ab, statt Path.GetFileName zu vertrauen: das
    // erkennt unter Linux nur '/' als Trennzeichen, ein von einem beliebigen Client eingeschickter
    // Windows-Pfad wie "..\..\evil.exe" (Backslash ist unter Linux ein ganz normales
    // Dateinamenszeichen) käme sonst dort unveraendert durch. Der Zeichen-Ersatz danach macht den
    // Namen zusaetzlich auf dem jeweils aktuellen Betriebssystem gueltig.
    private static string SanitizeFileName(string requestedFileName)
    {
        var lastSeparatorIndex = requestedFileName.LastIndexOfAny(['/', '\\']);
        var fileName = lastSeparatorIndex >= 0
            ? requestedFileName[(lastSeparatorIndex + 1)..]
            : requestedFileName;

        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = "Datei";
        }

        foreach (var invalidChar in Path.GetInvalidFileNameChars())
        {
            fileName = fileName.Replace(invalidChar, '_');
        }

        return fileName;
    }

    // CreateNew prueft und legt in einem Schritt an: zwei gleichzeitige Uploads mit demselben Namen
    // bekommen so nie dieselbe Datei.
    private FileStream CreateUniqueFile(string fileName)
    {
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var candidatePath = Path.Combine(options.TargetDirectory, fileName);

        for (var suffix = 2; ; suffix++)
        {
            try
            {
                return new FileStream(candidatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (File.Exists(candidatePath))
            {
                candidatePath = Path.Combine(options.TargetDirectory, $"{nameWithoutExtension} ({suffix}){extension}");
            }
        }
    }

    // Zaehlt die tatsaechlich gelesenen Bytes mit, statt sich auf Content-Length zu verlassen -
    // der Header kann fehlen oder nicht zum echten Body-Umfang passen.
    private static async Task CopyWithLimitAsync(
        Stream source,
        Stream destination,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        long totalBytesRead = 0;
        int bytesRead;

        while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            totalBytesRead += bytesRead;
            if (totalBytesRead > maxBytes)
            {
                throw new FileTooLargeException(maxBytes);
            }

            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
        }
    }
}

public sealed record FolderFile(string Name, long Size);
