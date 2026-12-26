using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace ClipboardPal.Core.Services;

/// <summary>Exchanges a single encrypted object with a user-selected HTTPS WebDAV collection.</summary>
public sealed class WebDavExchange
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private readonly Func<HttpMessageHandler> _createHandler;

    /// <summary>Keeps credentials on this origin and prevents cookies or automatic redirects between hosts.</summary>
    public WebDavExchange() : this(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        MaxResponseHeadersLength = 16
    })
    {
    }

    /// <summary>Allows deterministic transport tests without an external server.</summary>
    /// <param name="createHandler">Factory that creates the HTTP handler for each transfer</param>
    internal WebDavExchange(Func<HttpMessageHandler> createHandler) => _createHandler = createHandler;

    /// <summary>Accepts a bare collection address and separate credentials only.</summary>
    /// <param name="input">Candidate absolute collection address supplied separately from credentials</param>
    /// <returns>True for an accepted HTTPS address with a host and without user info, a query or a fragment</returns>
    public static bool IsCollection(string? input) =>
        input is { Length: > 0 and <= 2048 } && !input.Contains('\\') && !input.Any(char.IsControl) &&
        Uri.TryCreate(input, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrEmpty(address.Host) && address.UserInfo.Length == 0 &&
        address.Query.Length == 0 && address.Fragment.Length == 0 && address.Port > 0;

    /// <summary>Creates a new, unguessable filename without including the content or device identity.</summary>
    /// <returns>Fresh 32-character lowercase hexadecimal object identifier</returns>
    public static string NewCode() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>Restricts the object name to a fixed-size identifier rather than a relative URI.</summary>
    /// <param name="code">Candidate identifier used to construct the object filename</param>
    /// <returns>True for exactly 32 ASCII hexadecimal characters</returns>
    public static bool IsCode(string? code) => code is { Length: 32 } && code.All(char.IsAsciiHexDigit);

    /// <summary>Allows anonymous access or a single unambiguous Basic authentication pair.</summary>
    /// <param name="user">Optional WebDAV username without a colon or control characters</param>
    /// <param name="password">Optional WebDAV password without control characters</param>
    /// <returns>True when both values are empty or both satisfy the Basic authentication input rules</returns>
    public static bool IsValidCredentials(string user, string password) =>
        !user.Contains(':') && user.Length <= 256 && password.Length <= 1024 &&
        !user.Any(char.IsControl) && !password.Any(char.IsControl) && (user.Length == 0) == (password.Length == 0);

    /// <summary>Creates an object once. Even after an uncertain result, the same code cannot replace a prior upload.</summary>
    /// <param name="collection">Destination HTTPS collection address</param>
    /// <param name="code">Object identifier used to form the filename</param>
    /// <param name="envelope">Bounded encrypted envelope to upload</param>
    /// <param name="user">Username for this request, or an empty string for anonymous access</param>
    /// <param name="password">WebDAV password for this request, or an empty string for anonymous access</param>
    /// <param name="token">Caller cancellation token combined with the upload deadline</param>
    public async Task PutAsync(string collection, string code, byte[] envelope, string user, string password,
        CancellationToken token)
    {
        if (envelope.Length is 0 or > PasswordProtection.MaxEnvelopeBytes)
        {
            throw new InvalidDataException("Invalid exchange size.");
        }
        using var request = Request(
            method: HttpMethod.Put,
            collection: collection,
            code: code,
            user: user,
            password: password);
        request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        request.Content = new ByteArrayContent(envelope);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Deadline);
        using var client = new HttpClient(_createHandler());
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
            .ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            throw new HttpRequestException("Server did not confirm object creation.", null, response.StatusCode);
        }
    }

    /// <summary>Limits both header and body time, including unknown-length responses and stalled streams.</summary>
    /// <param name="collection">Source HTTPS collection address</param>
    /// <param name="code">Object identifier received from the sender</param>
    /// <param name="user">Username for this request, or an empty string for anonymous access</param>
    /// <param name="password">WebDAV password for this request, or an empty string for anonymous access</param>
    /// <param name="token">Caller cancellation token combined with the download deadline</param>
    /// <returns>Encrypted response bytes within the size limit and matching the declared length when present</returns>
    public async Task<byte[]> GetAsync(string collection, string code, string user, string password,
        CancellationToken token)
    {
        using var request = Request(
            method: HttpMethod.Get,
            collection: collection,
            code: code,
            user: user,
            password: password);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(Deadline);
        using var client = new HttpClient(_createHandler());
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
            .ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException("Server did not return the object.", null, response.StatusCode);
        }
        var length = response.Content.Headers.ContentLength;
        if (length is 0 or > PasswordProtection.MaxEnvelopeBytes)
        {
            throw new InvalidDataException("Invalid exchange size.");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        var bytes = await ClipExchange.ReadAsync(stream, deadline.Token).ConfigureAwait(false);
        if (length.HasValue && length.Value != bytes.Length)
        {
            throw new InvalidDataException("Incomplete exchange object.");
        }
        return bytes;
    }

    /// <summary>Builds one request using credentials supplied solely for the selected collection.</summary>
    /// <param name="method">HTTP method for the selected upload or download</param>
    /// <param name="collection">Validated HTTPS collection address</param>
    /// <param name="code">Validated object identifier used for the normalized filename</param>
    /// <param name="user">Username for Basic authentication, or empty for anonymous access</param>
    /// <param name="password">WebDAV password paired with the username</param>
    /// <returns>Request for the selected object with a no-store cache directive and optional Basic authorization</returns>
    private static HttpRequestMessage Request(HttpMethod method, string collection, string code, string user, string password)
    {
        if (!IsCollection(collection) || !IsCode(code) || !IsValidCredentials(user, password))
        {
            throw new ArgumentException("Invalid WebDAV address, code or credentials.");
        }
        var root = new Uri(collection.Trim().TrimEnd('/') + "/", UriKind.Absolute);
        var request = new HttpRequestMessage(method, new Uri(root, code.ToLowerInvariant() + ".clipshare"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        if (user.Length != 0)
        {
            var bytes = Encoding.UTF8.GetBytes($"{user}:{password}");
            try
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(bytes));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        return request;
    }
}
