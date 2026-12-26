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
    internal WebDavExchange(Func<HttpMessageHandler> createHandler) => _createHandler = createHandler;

    /// <summary>Accepts a bare collection address and separate credentials only.</summary>
    public static bool IsCollection(string? input) =>
        input is { Length: > 0 and <= 2048 } && !input.Contains('\\') && !input.Any(char.IsControl) &&
        Uri.TryCreate(input, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps &&
        !string.IsNullOrEmpty(address.Host) && address.UserInfo.Length == 0 &&
        address.Query.Length == 0 && address.Fragment.Length == 0 && address.Port > 0;

    /// <summary>Creates a new, unguessable filename without including the content or device identity.</summary>
    public static string NewCode() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>Restricts the object name to a fixed-size identifier rather than a relative URI.</summary>
    public static bool IsCode(string? code) => code is { Length: 32 } && code.All(char.IsAsciiHexDigit);

    /// <summary>Allows anonymous access or a single unambiguous Basic authentication pair.</summary>
    public static bool IsValidCredentials(string user, string password) =>
        !user.Contains(':') && user.Length <= 256 && password.Length <= 1024 &&
        !user.Any(char.IsControl) && !password.Any(char.IsControl) && (user.Length == 0) == (password.Length == 0);

    /// <summary>Creates an object once. Even after an uncertain result, the same code cannot replace a prior upload.</summary>
    public async Task PutAsync(string collection, string code, byte[] envelope, string user, string password,
        CancellationToken token)
    {
        if (envelope.Length is 0 or > PasswordProtection.MaxEnvelopeBytes)
        {
            throw new InvalidDataException("Invalid exchange size.");
        }
        using var request = Request(HttpMethod.Put, collection, code, user, password);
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
    public async Task<byte[]> GetAsync(string collection, string code, string user, string password,
        CancellationToken token)
    {
        using var request = Request(HttpMethod.Get, collection, code, user, password);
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
