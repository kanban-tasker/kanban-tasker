using System.Security.Cryptography;

namespace KanbanTasker.Application.Notifications;

public sealed record WebPushConfigurationStatus(bool IsEnabled, bool IsReady, string ReasonCode);

public static class WebPushConfigurationEvaluator
{
    public const string DisabledReason = "web_push_disabled";
    public const string MissingKeysReason = "web_push_keys_missing";
    public const string InvalidKeysReason = "web_push_keys_invalid";
    public const string InvalidSubjectReason = "web_push_subject_invalid";
    public const string InvalidServiceWorkerPathReason = "web_push_service_worker_path_invalid";
    public const string ReadyReason = "ready";

    public static WebPushConfigurationStatus Evaluate(WebPushOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            return new(false, false, DisabledReason);
        }

        if (string.IsNullOrWhiteSpace(options.PublicKey) || string.IsNullOrWhiteSpace(options.PrivateKey))
        {
            return new(true, false, MissingKeysReason);
        }

        if (!HasValidSubject(options.Subject))
        {
            return new(true, false, InvalidSubjectReason);
        }

        if (!HasValidServiceWorkerPath(options.ServiceWorkerPath))
        {
            return new(true, false, InvalidServiceWorkerPathReason);
        }

        return KeysMatch(options.PublicKey, options.PrivateKey)
            ? new(true, true, ReadyReason)
            : new(true, false, InvalidKeysReason);
    }

    private static bool HasValidSubject(string subject)
    {
        if (!Uri.TryCreate(subject?.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            ? !string.IsNullOrWhiteSpace(uri.Host)
            : uri.Scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase) &&
              subject.Trim().Length > "mailto:".Length;
    }

    private static bool HasValidServiceWorkerPath(string path)
    {
        var value = path?.Trim() ?? string.Empty;
        return value.StartsWith("/", StringComparison.Ordinal) &&
               !value.StartsWith("//", StringComparison.Ordinal) &&
               !value.Contains('?') &&
               !value.Contains('#') &&
               Uri.TryCreate(value, UriKind.Relative, out _);
    }

    private static bool KeysMatch(string encodedPublicKey, string encodedPrivateKey)
    {
        if (!TryDecodeBase64Url(encodedPublicKey, out var publicKey) ||
            !TryDecodeBase64Url(encodedPrivateKey, out var privateKey))
        {
            return false;
        }

        try
        {
            if (publicKey.Length != 65 || publicKey[0] != 4 || privateKey.Length != 32)
            {
                return false;
            }

            var publicParameters = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint
                {
                    X = publicKey[1..33],
                    Y = publicKey[33..65]
                }
            };
            var privateParameters = publicParameters;
            privateParameters.D = privateKey;
            var probe = "kanban-tasker-web-push-configuration"u8.ToArray();

            using var signer = ECDsa.Create(privateParameters);
            using var verifier = ECDsa.Create(publicParameters);
            var signature = signer.SignData(probe, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return verifier.VerifyData(probe, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
        }
    }

    private static bool TryDecodeBase64Url(string value, out byte[] decoded)
    {
        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not '-' and not '_'))
        {
            decoded = [];
            return false;
        }

        try
        {
            var normalized = trimmed.Replace('-', '+').Replace('_', '/');
            normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
            decoded = Convert.FromBase64String(normalized);
            return true;
        }
        catch (FormatException)
        {
            decoded = [];
            return false;
        }
    }
}
