using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Soenneker.Cloudflare.Validators.Request.Functions.Abstract;
using Soenneker.Validators.Validator;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.AsyncSingleton;
using Soenneker.Utils.File.Abstract;
using Soenneker.Extensions.String;
using Soenneker.Utils.Paths.Resources.Abstract;

namespace Soenneker.Cloudflare.Validators.Request.Functions;

/// <inheritdoc cref="ICloudflareRequestValidator" />
public sealed class CloudflareRequestValidator : Validator, ICloudflareRequestValidator
{
    private static readonly Action<ILogger, string, Exception?> _logMatch =
        LoggerMessage.Define<string>(LogLevel.Debug, default, "Incoming certificate thumbprint ({Incoming}) matches a current Cloudflare certificate thumbprint", new LogDefineOptions { SkipEnabledCheck = true });

    private readonly AsyncSingleton<HashSet<string>> _thumbprintsSet;
    private readonly IFileUtil _fileUtil;
    private readonly IResourcesPathUtil _resourcesPathUtil;

    private readonly bool _log;

    public CloudflareRequestValidator(ILogger<CloudflareRequestValidator> logger, IFileUtil fileUtil, IResourcesPathUtil resourcesPathUtil, IConfiguration configuration) : base(logger)
    {
        _fileUtil = fileUtil;
        _resourcesPathUtil = resourcesPathUtil;
        _log = configuration.GetValue<bool>("Cloudflare:RequestValidatorLog");

        _thumbprintsSet = new AsyncSingleton<HashSet<string>>(this,
            static (state, token) => ((CloudflareRequestValidator)state).CreateThumbprintsSet(token));
    }

    private async ValueTask<HashSet<string>> CreateThumbprintsSet(CancellationToken token)
    {
        string path = await _resourcesPathUtil.GetResourceFilePath("cloudflareorigincerts.txt", token).NoSync();

        return await _fileUtil.ReadToHashSet(path, StringComparer.OrdinalIgnoreCase, cancellationToken: token).NoSync();
    }

    public async ValueTask<bool> IsFromCloudflare(HttpRequestData req, CancellationToken cancellationToken = default)
    {
        // Azure App Service forwards the client certificate as base64 in X-ARR-ClientCert
        if (!req.Headers.TryGetValues("X-ARR-ClientCert", out IEnumerable<string>? values))
        {
            return false;
        }

        string? b64 = values.FirstOrDefault();

        if (b64.IsNullOrWhiteSpace())
            return false;

        try
        {
            byte[] raw = b64.ToBytesFromBase64();
            using X509Certificate2 cert = X509CertificateLoader.LoadCertificate(raw);
            HashSet<string> thumbprints = await _thumbprintsSet.Get(cancellationToken).NoSync();
            return MatchesCertificate(cert, thumbprints);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private bool MatchesCertificate(X509Certificate2 certificate, HashSet<string> thumbprints)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(certificate.RawDataMemory.Span, hash);
        Span<char> hex = stackalloc char[SHA256.HashSizeInBytes * 2];
        Convert.TryToHexString(hash, hex, out _);

        bool matches = thumbprints.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup)
            ? lookup.Contains(hex)
            : thumbprints.Contains(hex.ToString());

        if (matches && _log && Logger.IsEnabled(LogLevel.Debug))
            _logMatch(Logger, hex.ToString(), null);

        return matches;
    }

    public async ValueTask<bool> Validate(string thumbprint, CancellationToken cancellationToken = default)
    {
        if (thumbprint.IsNullOrWhiteSpace())
        {
            if (_log)
                Logger.LogDebug("Thumbprint was null or whitespace");

            return false;
        }

        if ((await _thumbprintsSet.Get(cancellationToken).NoSync()).Contains(thumbprint))
        {
            if (_log && Logger.IsEnabled(LogLevel.Debug))
                _logMatch(Logger, thumbprint, null);

            return true;
        }

        return false;
    }

    public ValueTask DisposeAsync()
    {
        return _thumbprintsSet.DisposeAsync();
    }

    public void Dispose()
    {
        _thumbprintsSet.Dispose();
    }
}
