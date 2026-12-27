using ControlFS.Core.Contracts;
using ControlFS.Core.Models;
using ControlFS.Core.Policies;
using SharpCompress.Common;

namespace ControlFS.Infrastructure.Archives.Security;

/// <summary>
/// Traduz exceções do motor e do sistema em categorias do produto. Onde o motor não distingue
/// causas (ex.: ZipCrypto com senha errada que passa na verificação do cabeçalho), a categoria
/// declara a incerteza (<see cref="OperationErrorKind.WrongPasswordOrCorrupt"/>).
/// </summary>
internal static class ErrorMapper
{
    private const int ErrorHandleDiskFull = unchecked((int)0x80070027);
    private const int ErrorDiskFull = unchecked((int)0x80070070);
    private const int UnixEnospc = 28;

    public static (OperationErrorKind Kind, string Message) Map(Exception ex, bool entryEncrypted = false) => ex switch
    {
        FileOperationException f => (f.Kind, f.Message),
        ArchiveAccessException a => (a.Kind, a.Message),
        OperationCanceledException => (OperationErrorKind.Cancelled, "Operation canceled."),
        CryptographicException c when c.Message.Contains("No password", StringComparison.OrdinalIgnoreCase) =>
            (OperationErrorKind.PasswordRequired, "The archive is password-protected."),
        CryptographicException c when c.Message.Contains("did not match", StringComparison.OrdinalIgnoreCase) =>
            (OperationErrorKind.WrongPassword, "Incorrect password."),
        // WinZip AES: o verificador de 2 bytes derivado da senha não confere (SharpCompress lança "bad password").
        InvalidFormatException f when f.Message.Contains("bad password", StringComparison.OrdinalIgnoreCase) =>
            (OperationErrorKind.WrongPassword, "Incorrect password."),
        CryptographicException => (OperationErrorKind.WrongPasswordOrCorrupt, "Incorrect password or corrupt data (the engine cannot distinguish)."),
        MultiVolumeExtractionException or MultipartStreamRequiredException =>
            (OperationErrorKind.MissingVolume, "The archive is part of a volume set; missing or unsupported volume."),
        IncompleteArchiveException => (OperationErrorKind.Corrupt, "Incomplete or truncated archive."),
        NotSupportedException or ArgumentException when ex.Message.Contains("support", StringComparison.OrdinalIgnoreCase) =>
            (OperationErrorKind.UnsupportedMethod, "Unsupported compression method or feature."),
        SharpCompressException or InvalidDataException or EndOfStreamException =>
            entryEncrypted
                ? (OperationErrorKind.WrongPasswordOrCorrupt, "Incorrect password or corrupt data (the engine cannot distinguish).")
                : (OperationErrorKind.Corrupt, "Corrupt archive or invalid format."),
        UnauthorizedAccessException => (OperationErrorKind.AccessDenied, "Permission denied."),
        DirectoryNotFoundException or DriveNotFoundException => (OperationErrorKind.DestinationUnavailable, "Destination unavailable (folder or drive removed?)."),
        IOException io when io.HResult is ErrorDiskFull or ErrorHandleDiskFull or UnixEnospc =>
            (OperationErrorKind.InsufficientSpace, "Insufficient space at destination."),
        _ => Friendly(ex),
    };

    /// <summary>Demais erros do sistema: a categoria legível do tradutor único (o texto cru só no log).</summary>
    private static (OperationErrorKind Kind, string Message) Friendly(Exception ex)
    {
        var error = UserErrors.Describe(ex, "Archive");
        return (UserErrors.OperationKind(error.Kind), error.Text);
    }
}
