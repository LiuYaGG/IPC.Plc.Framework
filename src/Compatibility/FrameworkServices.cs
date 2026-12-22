using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.OpenSsl;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

namespace IPC.Plc.Framework.Compatibility;

internal static partial class Compat
{
    internal static ushort NewTransactionId()
    {
        using var rng = RandomNumberGenerator.Create();
        var bytes = new byte[2];
        do { rng.GetBytes(bytes); } while ((bytes[0] | bytes[1]) == 0);
        return BitConverter.ToUInt16(bytes, 0);
    }

    // Dispose() on CLR 4 may wait for a callback that needs the scheduler lock.
    // Only the two call sites holding that lock need deferred release.
    internal static void ReleaseUnderLock(CancellationTokenRegistration registration)
    {
        if (!registration.Equals(default(CancellationTokenRegistration)))
            ThreadPool.UnsafeQueueUserWorkItem(static state => ((CancellationTokenRegistration)state!).Dispose(), registration);
    }

    internal static async ValueTask DisposeAsync(this Timer timer)
    {
        using var finished = new ManualResetEvent(false);
        if (!timer.Dispose(finished) || finished.WaitOne(0)) return;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(finished, static (state, _) =>
            ((TaskCompletionSource<bool>)state!).TrySetResult(true), done, Timeout.Infinite, true);
        try { await done.Task.ConfigureAwait(false); }
        finally { wait.Unregister(null); }
    }

    internal static string TrimDirectoryEnd(string path)
    {
        string root = Path.GetPathRoot(path)!;
        return path.Length == root.Length ? path : path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    // Only public authentication keys are accepted. Keep DER/SPKI fingerprints
    // identical to the modern RSA.ExportSubjectPublicKeyInfo implementation.
    internal static void ImportFromPem(this RSA rsa, string pem)
    {
        var reader = new PemReader(new StringReader(pem));
        if (reader.ReadObject() is not RsaKeyParameters { IsPrivate: false } key || reader.ReadObject() != null)
            throw new CryptographicException("Expected one RSA public key.");
        rsa.ImportParameters(DotNetUtilities.ToRSAParameters(key));
    }
    internal static byte[] ExportSubjectPublicKeyInfo(this RSA rsa) =>
        SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(
            DotNetUtilities.GetRsaPublicKey(rsa.ExportParameters(false))).GetDerEncoded();

    internal static string ExportSubjectPublicKeyInfoPem(this RSA rsa) =>
        "-----BEGIN PUBLIC KEY-----\n" +
        Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo(), Base64FormattingOptions.InsertLineBreaks)
            .Replace("\r\n", "\n") + "\n-----END PUBLIC KEY-----";
}
