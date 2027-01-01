using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HeyueGal.Toolbox.Services;

/// <summary>模块发布清单签名验签（ECDSA P-256 / SHA-256）。</summary>
public static class ModuleSignature
{
    public const string Alg = "ES256";

    public const string TestKeyId = "hy-test-1";

    internal const string ReleaseKeyId = "hy-modules-2026-01";

    private static readonly Dictionary<string, string> TrustedKeys = new(StringComparer.Ordinal)
    {
#if HY_PORTABLE
        ["hy-offline-1"] = ReadOfflineKey(),
#endif
        [ReleaseKeyId] =
            "-----BEGIN PUBLIC KEY-----\n" +
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAElvSk/3BgSuIeS5n4YiboDiVGi79G\n" +
            "U7MSY+rLTjXOyMeeS1ytsfcrVPVeVmO7wqTp54y2RNx3CTycDXvYU96OEg==\n" +
            "-----END PUBLIC KEY-----"
    };

#if HY_PORTABLE
    private static string ReadOfflineKey()
    {
        using var stream = typeof(ModuleSignature).Assembly.GetManifestResourceStream("Offline.PublicKey");
        using var reader = new System.IO.StreamReader(stream);
        return reader.ReadToEnd();
    }
#endif

    private static readonly Dictionary<string, string> TestKeys = new(StringComparer.Ordinal)
    {
        [TestKeyId] =
            "-----BEGIN PUBLIC KEY-----\n" +
            "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEcANa9jVa1p2bC9nuyy2bACl60hrZ\n" +
            "hQgUkkEI+eGVLGVJD7U/75s4bBJ6rhhZP8LaPgyRlsSl+eiG3xI0QDOsDg==\n" +
            "-----END PUBLIC KEY-----"
    };

    /// <summary>是否接受测试密钥（hy-test-*）。默认 false，仅测试/开发构建显式开启。</summary>
    public static bool AllowTestKeys { get; set; } = false;

    internal static bool HasVerificationKey => TrustedKeys.Count != 0 || (AllowTestKeys && TestKeys.Count != 0);

    public static string Sign(string payload, string privateKeyPem, string keyId)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(privateKeyPem);
        var sig = ecdsa.SignData(Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256);
        var doc = new Dictionary<string, object>
        {
            ["alg"] = Alg,
            ["keyId"] = keyId,
            ["value"] = Convert.ToBase64String(sig)
        };
        return JsonSerializer.Serialize(doc);
    }

    public static string Verify(string payload, string sigJson, out string errorCode)
    {
        errorCode = "";
        try
        {
            if (string.IsNullOrWhiteSpace(sigJson)) { errorCode = "signature_missing"; return null; }
            using var doc = JsonDocument.Parse(sigJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { errorCode = "signature_invalid"; return null; }
            var alg = root.TryGetProperty("alg", out var a) ? (a.GetString() ?? "") : "";
            var keyId = root.TryGetProperty("keyId", out var k) ? (k.GetString() ?? "") : "";
            var value = root.TryGetProperty("value", out var v) ? (v.GetString() ?? "") : "";
            if (!string.Equals(alg, Alg, StringComparison.Ordinal)) { errorCode = "signature_invalid"; return null; }
            if (string.IsNullOrEmpty(keyId) || string.IsNullOrEmpty(value)) { errorCode = "signature_missing"; return null; }
            string pub = null;
            if (TrustedKeys.TryGetValue(keyId, out var trusted)) pub = trusted;
            else if (AllowTestKeys && TestKeys.TryGetValue(keyId, out var test)) pub = test;
            if (string.IsNullOrEmpty(pub)) { errorCode = "untrusted_key"; return null; }
            byte[] sig;
            try { sig = Convert.FromBase64String(value); }
            catch { errorCode = "signature_invalid"; return null; }
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(pub);
            var ok = ecdsa.VerifyData(Encoding.UTF8.GetBytes(payload ?? ""), sig, HashAlgorithmName.SHA256);
            if (!ok) { errorCode = "signature_invalid"; return null; }
            return keyId;
        }
        catch
        {
            errorCode = "signature_invalid";
            return null;
        }
    }

    public static void RegisterTestKey(string keyId, string publicKeyPem)
    {
        if (!string.IsNullOrEmpty(keyId) && !string.IsNullOrEmpty(publicKeyPem)) TestKeys[keyId] = publicKeyPem;
    }

    public static void ClearTestKeys() => TestKeys.Clear();
}
