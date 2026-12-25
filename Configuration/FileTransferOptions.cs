namespace YFRemote.Server.Configuration;

public sealed class FileTransferOptions
{
    public const string SectionName = "FileTransfer";

    // Aenderbar im Fenster am PC, gilt ab der naechsten Datei.
    public string TargetDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "YFRemote");

    public long MaxFileSizeBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(TargetDirectory))
        {
            throw new InvalidOperationException("FileTransfer:TargetDirectory must not be empty.");
        }

        if (MaxFileSizeBytes <= 0)
        {
            throw new InvalidOperationException("FileTransfer:MaxFileSizeBytes must be greater than zero.");
        }
    }
}
