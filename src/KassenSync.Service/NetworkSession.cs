using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using KassenSync.Core.Models;
using KassenSync.Core.Services;

namespace KassenSync.Service;

internal static class NetworkSession
{
    private const string KeyName = "OrdnerSync.Network.v1";
    private static readonly object KeyLock = new();

    private static RSACng Key()
    {
        lock (KeyLock)
        {
            using var key = CngKey.Exists(KeyName) ? CngKey.Open(KeyName) :
                CngKey.Create(CngAlgorithm.Rsa, KeyName, new CngKeyCreationParameters
                {
                    Parameters = { new CngProperty("Length", BitConverter.GetBytes(3072), CngPropertyOptions.None) }
                });
            return new RSACng(key);
        }
    }

    public static string PublicKey()
    {
        using var key = Key();
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    public static async Task Run(SyncJob job, Func<Task> action)
    {
        var shares = NetworkAccess.Shares(job);
        if (shares.Length == 0 || job.Options?.NetworkSid is null && job.Options?.NetworkSecret is null)
        {
            await action();
            return;
        }
        try
        {
            using var token = job.Options.NetworkSecret is null
                ? InteractiveToken(job.Options.NetworkSid!)
                : OutboundToken(job);
            await WindowsIdentity.RunImpersonatedAsync(token, action);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new IOException("Zugriff verweigert. Freigabe- und Ordnerrechte sowie Anmeldedaten prüfen. " + ex.Message, ex);
        }
        catch (Win32Exception ex)
        {
            throw new IOException("Windows-Netzwerkanmeldung fehlgeschlagen. " + ex.Message, ex);
        }
    }

    private static SafeAccessTokenHandle InteractiveToken(string sid)
    {
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var buffer, out var count))
            throw new Win32Exception();
        try
        {
            for (int i = 0; i < count; i++)
            {
                var session = Marshal.PtrToStructure<Session>(buffer + i * Marshal.SizeOf<Session>());
                if (session.Id == 0 || !WTSQueryUserToken(session.Id, out var token)) continue;
                using var identity = new WindowsIdentity(token.DangerousGetHandle());
                if (identity.User?.Value == sid) return token;
                token.Dispose();
            }
        }
        finally { WTSFreeMemory(buffer); }
        throw new IOException("Windows-Benutzer des Jobs ist nicht angemeldet. Für Betrieb ohne Anmeldung eigene Netzwerkdaten hinterlegen.");
    }

    private static SafeAccessTokenHandle OutboundToken(SyncJob job)
    {
        var account = job.Options!.NetworkAccount!;
        using var rsa = Key();
        byte[] clear;
        try { clear = rsa.Decrypt(Convert.FromBase64String(job.Options.NetworkSecret!), RSAEncryptionPadding.OaepSHA256); }
        catch (CryptographicException) { throw new IOException("Kennwort auf diesem PC erneut hinterlegen."); }
        try
        {
            if (clear.Length <= 32 || !CryptographicOperations.FixedTimeEquals(clear.AsSpan(0,32), NetworkAccess.Binding(job, account)))
                throw new IOException("Freigabe oder Benutzer geändert. Kennwort erneut eingeben.");
            var parts = account.Split('\\', 2);
            // LOGON32_LOGON_NEW_CREDENTIALS isolates SMB credentials from other jobs.
            if (!LogonUser(parts[^1], parts.Length == 2 ? parts[0] : null,
                Encoding.UTF8.GetString(clear,32,clear.Length - 32), 9, 3, out var token))
                throw new Win32Exception();
            return token;
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Session { public int Id; public IntPtr Name; public int State; }
    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr buffer, out int count);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr buffer);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(int session, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUser(string user, string? domain, string password, int type, int provider, out SafeAccessTokenHandle token);
}
