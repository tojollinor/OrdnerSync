using System.Security.Cryptography;
using System.Text;
using KassenSync.Core.Models;

namespace KassenSync.Core.Services;

public static class NetworkAccess
{
    public static string[] Shares(SyncJob job) =>
        new[] { job.SourceFolder, job.TargetFolder }
            .Where(p => p.StartsWith(@"\\", StringComparison.Ordinal))
            .Select(p => Path.GetPathRoot(Path.GetFullPath(p))!.TrimEnd('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public static byte[] Binding(SyncJob job, string account) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", new[] { job.Id, account }
            .Concat(Shares(job).Select(s => s.ToUpperInvariant())))));

    public static string Encrypt(SyncJob job, string account, string password, string publicKey)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        var bytes = Encoding.UTF8.GetBytes(password);
        var clear = Binding(job, account).Concat(bytes).ToArray();
        try
        {
            if (clear.Length > rsa.KeySize / 8 - 66)
                throw new InvalidOperationException("Kennwort zu lang für die verschlüsselte Speicherung.");
            return Convert.ToBase64String(rsa.Encrypt(clear, RSAEncryptionPadding.OaepSHA256));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            CryptographicOperations.ZeroMemory(clear);
        }
    }
}
