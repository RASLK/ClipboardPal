using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ClipboardPal.Core.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;

internal static class Program
{
    private const string CollectionPath = "/remote.php/dav/files/fixture/Shared Clips/";
    private const string User = "fixture";
    private const string Marker = "ClipboardPal synthetic integration";

    /// <summary>
    /// Runs the Linux-only WebDAV transport checks and reports their result without logging request data
    /// </summary>
    /// <param name="args">Pass --untrusted to check rejection before any HTTP request</param>
    /// <returns>Zero when all acceptance checks pass, or one on failure</returns>
    private static async Task<int> Main(string[] args)
    {
        try
        {
            Require(OperatingSystem.IsLinux(), "This acceptance check requires Linux.");
            Require(args is [] or ["--untrusted"], "Unexpected acceptance mode.");
            var trusted = args.Length == 0;
            await RunAsync(trusted);
            Console.WriteLine(trusted
                ? "WebDAV acceptance passed: HTTPS PUT 201, overwrite 412, chunked GET, and blocked 302."
                : "WebDAV acceptance passed: unknown certificate rejected before HTTP.");
            return 0;
        }
        catch (CheckFailed error)
        {
            Console.Error.WriteLine($"WebDAV acceptance failed: {error.Message}");
        }
        catch (HttpRequestException error)
        {
            Console.Error.WriteLine($"WebDAV request failed: {error.HttpRequestError}, HTTP {(int?)error.StatusCode}.");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"WebDAV acceptance failed: {error.GetType().Name}.");
        }

        return 1;
    }

    /// <summary>
    /// Creates a loopback certificate and exposes only its public part through the process trust file
    /// </summary>
    /// <param name="trusted">Whether this process should trust the generated public certificate</param>
    private static async Task RunAsync(bool trusted)
    {
        var trustDirectory = Environment.GetEnvironmentVariable("SSL_CERT_DIR");
        var trustFile = Environment.GetEnvironmentVariable("SSL_CERT_FILE");
        if (trustDirectory is null || trustFile is null ||
            !Path.IsPathFullyQualified(trustDirectory) || !Path.IsPathFullyQualified(trustFile) ||
            trustDirectory.Contains(Path.PathSeparator))
        {
            throw new CheckFailed("Set SSL_CERT_FILE and SSL_CERT_DIR at process startup using a fresh temporary directory.");
        }

        trustDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trustDirectory));
        trustFile = Path.GetFullPath(trustFile);
        Require(Path.GetDirectoryName(trustFile) == trustDirectory, "SSL_CERT_FILE must be directly inside SSL_CERT_DIR.");
        Require(Directory.Exists(trustDirectory) && !Directory.EnumerateFileSystemEntries(trustDirectory).Any(),
            "The temporary trust directory must already exist and be empty.");

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            subjectName: "CN=ClipboardPal acceptance",
            key: key,
            hashAlgorithm: HashAlgorithmName.SHA256,
            padding: RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: false,
            hasPathLengthConstraint: false,
            pathLengthConstraint: 0,
            critical: true));
        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(2));
        var wroteTrustFile = false;
        try
        {
            if (trusted)
            {
                using var stream = File.Open(
                    path: trustFile,
                    mode: FileMode.CreateNew,
                    access: FileAccess.Write,
                    share: FileShare.None);
                wroteTrustFile = true;
                using var writer = new StreamWriter(stream);
                writer.Write(certificate.ExportCertificatePem());
            }

            HttpClient.DefaultProxy = new WebProxy();
            await VerifyTransportAsync(
                certificate: certificate,
                scratchDirectory: trustDirectory,
                trusted: trusted,
                token: deadline.Token);
        }
        finally
        {
            if (wroteTrustFile)
            {
                File.Delete(trustFile);
            }
        }
    }

    /// <summary>
    /// Runs the production client against a single loopback HTTP/1.1 TLS endpoint
    /// </summary>
    /// <param name="certificate">The short-lived loopback server certificate</param>
    /// <param name="scratchDirectory">The isolated content root for the fixture host</param>
    /// <param name="trusted">Whether the TLS handshake is expected to succeed</param>
    /// <param name="token">The shared deadline for the host and all requests</param>
    private static async Task VerifyTransportAsync(X509Certificate2 certificate, string scratchDirectory, bool trusted,
        CancellationToken token)
    {
        var code = WebDavExchange.NewCode();
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        var credential = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
        var authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{credential}"));
        var text = Marker + "\n" + string.Concat(Enumerable.Repeat("社🚀", 6900));
        var envelope = ClipExchange.Pack(
            text: text,
            password: password,
            now: DateTimeOffset.UtcNow,
            token: token);
        var objectPath = CollectionPath + code + ".clipshare";
        var target = objectPath.Replace(" ", "%20", StringComparison.Ordinal);
        int requestCount = 0;
        byte[]? stored = null;
        string? rejection = null;

        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { ContentRootPath = scratchDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = PasswordProtection.MaxEnvelopeBytes;
            options.Listen(IPAddress.Loopback, 0, endpoint =>
            {
                endpoint.Protocols = HttpProtocols.Http1;
                endpoint.UseHttps(certificate);
            });
        });
        await using var app = builder.Build();
        app.Run(async context =>
        {
            var ordinal = Interlocked.Increment(ref requestCount);
            var request = context.Request;
            var response = context.Response;
            using var requestLifetime = CancellationTokenSource.CreateLinkedTokenSource(token, context.RequestAborted);
            var requestToken = requestLifetime.Token;
            try
            {
                Require(request.IsHttps && request.Protocol == "HTTP/1.1", "Expected HTTP/1.1 over TLS.");
                Require(request.Path == objectPath && context.Features.Get<IHttpRequestFeature>()?.RawTarget == target,
                    "The collection path or its space encoding did not match.");
                Require(request.Headers.Authorization == authorization && request.Headers.CacheControl == "no-store" &&
                    !request.Headers.ContainsKey("Cookie"), "Unexpected authorization, cache or cookie headers.");

                if (ordinal <= 2)
                {
                    Require(HttpMethods.IsPut(request.Method) && request.Headers.IfNoneMatch == "*" &&
                        request.ContentType == "application/octet-stream" && request.ContentLength == envelope.Length,
                        "Expected a conditional PUT with the encrypted envelope's media type and length.");
                    if (Volatile.Read(ref stored) is not null)
                    {
                        response.StatusCode = StatusCodes.Status412PreconditionFailed;
                        return;
                    }

                    var incoming = await ClipExchange.ReadAsync(request.Body, requestToken);
                    Volatile.Write(ref stored, incoming);
                    response.StatusCode = StatusCodes.Status201Created;
                    return;
                }

                Require(HttpMethods.IsGet(request.Method) && !request.Headers.ContainsKey("If-None-Match"),
                    "Expected the GET to omit the PUT precondition.");
                if (ordinal == 3)
                {
                    var data = Volatile.Read(ref stored) ?? throw new CheckFailed("GET ran before the object was stored.");
                    var split = data.Length / 2;
                    await response.Body.WriteAsync(data.AsMemory(0, split), requestToken);
                    await response.Body.FlushAsync(requestToken);
                    Require(response.ContentLength is null && response.Headers.TransferEncoding == "chunked",
                        "Kestrel did not select chunked response framing.");
                    await response.Body.WriteAsync(data.AsMemory(split), requestToken);
                    return;
                }

                Require(ordinal == 4, "The client made an unexpected additional request.");
                response.Redirect("/unrequested-redirect-target");
            }
            catch (CheckFailed error)
            {
                Interlocked.CompareExchange(ref rejection, error.Message, null);
                if (response.HasStarted)
                {
                    context.Abort();
                }
                else
                {
                    response.StatusCode = StatusCodes.Status400BadRequest;
                }
            }
        });

        try
        {
            await app.StartAsync(token);
            var origin = new Uri(app.Urls.Single());
            Require(origin.Scheme == Uri.UriSchemeHttps && origin.Host == "127.0.0.1",
                "The fixture did not bind to IPv4 loopback HTTPS.");
            var collection = origin.GetLeftPart(UriPartial.Authority) + CollectionPath;
            var client = new WebDavExchange();

            try
            {
                await client.PutAsync(
                    collection: collection,
                    code: code,
                    envelope: envelope,
                    user: User,
                    password: credential,
                    token: token);
            }
            catch (HttpRequestException error) when (!trusted && error.HttpRequestError == HttpRequestError.SecureConnectionError)
            {
                Require(Volatile.Read(ref requestCount) == 0, "An HTTP request reached the untrusted server.");
                return;
            }
            Require(trusted, "The client accepted an untrusted certificate.");
            var uploaded = Volatile.Read(ref stored);
            Require(uploaded is not null && uploaded.AsSpan().SequenceEqual(envelope) &&
                uploaded.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Marker)) < 0,
                "The server did not receive exactly the encrypted envelope.");

            // A different body makes the retained first upload observable after the second PUT.
            var replacement = envelope.ToArray();
            replacement[^1] ^= 1;
            await ExpectStatusAsync(HttpStatusCode.PreconditionFailed,
                () => client.PutAsync(
                    collection: collection,
                    code: code,
                    envelope: replacement,
                    user: User,
                    password: credential,
                    token: token));
            var downloaded = await client.GetAsync(
                collection: collection,
                code: code,
                user: User,
                password: credential,
                token: token);
            Require(downloaded.AsSpan().SequenceEqual(envelope), "The chunked GET did not return the original envelope.");
            Require(ClipExchange.Unpack(
                envelope: downloaded,
                password: password,
                now: DateTimeOffset.UtcNow,
                token: token).Text == text,
                "The downloaded text did not round-trip as Unicode.");

            await ExpectStatusAsync(HttpStatusCode.Redirect,
                () => client.GetAsync(
                    collection: collection,
                    code: code,
                    user: User,
                    password: credential,
                    token: token));
            Require(Volatile.Read(ref requestCount) == 4, "Expected exactly four HTTP requests.");
        }
        catch (Exception) when (Volatile.Read(ref rejection) is { } failure)
        {
            throw new CheckFailed(failure);
        }
        finally
        {
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(shutdown.Token);
        }
    }

    /// <summary>
    /// Requires the production client to surface a specific unsuccessful response status
    /// </summary>
    /// <param name="status">The HTTP status the client must report</param>
    /// <param name="operation">The WebDAV request expected to fail</param>
    private static async Task ExpectStatusAsync(HttpStatusCode status, Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (HttpRequestException error) when (error.StatusCode == status)
        {
            return;
        }

        throw new CheckFailed($"The client accepted a response with HTTP {(int)status}.");
    }

    /// <summary>
    /// Fails one acceptance condition without attaching request or response data
    /// </summary>
    /// <param name="condition">The contract condition being checked</param>
    /// <param name="message">The fixed diagnostic to report on failure</param>
    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new CheckFailed(message);
        }
    }

    /// <summary>
    /// Represents a failure that can be printed without revealing the fixture inputs
    /// </summary>
    /// <param name="message">The failure description without request data</param>
    private sealed class CheckFailed(string message) : Exception(message);
}
