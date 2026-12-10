using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Util.Store;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.Core;

/// <summary>
/// Obtains photo creation timestamps via the Google Photos Picker API.
///
/// This replaces the deprecated Library API path: the
/// <c>photoslibrary.readonly</c> scope was removed on 2025-03-31, so
/// third-party apps can no longer enumerate a user's library with
/// <c>mediaItems:search</c>. With the Picker API the user manually selects
/// photos in a Google-hosted dialog; the app then reads the picked items.
///
/// Consequence: there is no server-side date filter. The user is responsible
/// for selecting every photo that still exists in Google Photos for the range
/// being cleaned up. Anything they miss becomes a false deletion candidate,
/// which is why PhotoRecull defaults to a dry run and staging.
/// </summary>
public class GooglePhotosPickerClient
{
    private const string PickerScope   = "https://www.googleapis.com/auth/photospicker.mediaitems.readonly";
    private const string SessionsUrl   = "https://photospicker.googleapis.com/v1/sessions";
    private const string MediaItemsUrl = "https://photospicker.googleapis.com/v1/mediaItems";
    private const string RevokeUrl     = "https://oauth2.googleapis.com/revoke";
    private const int PageSize = 100;

    private readonly ClientSecrets _oauthClient;
    private readonly IDataStore _tokenStore;
    private readonly string? _browser;

    public GooglePhotosPickerClient(ClientSecrets oauthClient, IDataStore tokenStore, string? browser = null)
    {
        _oauthClient = oauthClient;
        _tokenStore = tokenStore;
        _browser = browser;
    }

    public static async Task<ClientSecrets> LoadOAuthClientFromCredentialsFileAsync(string credentialsPath)
    {
        await using var stream = File.OpenRead(credentialsPath);
        return (await GoogleClientSecrets.FromStreamAsync(stream)).Secrets;
    }

    /// <summary>
    /// Runs the OAuth2 flow (browser on first run, cached token afterwards)
    /// and returns an authorized HttpClient scoped to the Picker API.
    ///
    /// A saved sign-in Google turns down is cleared and the consent flow is
    /// re-run, so the caller never has to delete it by hand: one that expired or
    /// was revoked (invalid_grant), or one another OAuth client made
    /// (unauthorized_client). Anything else Google turns down is a
    /// <see cref="GoogleSignInException"/>.
    /// </summary>
    public async Task<HttpClient> AuthorizeAsync(
        Action? onReauthenticatingAfterExpiredToken = null, CancellationToken cancellationToken = default)
    {
        await ForgetSignInSavedBeforeClientsAsync(_tokenStore);
        UserCredential credential;
        try
        {
            try
            {
                credential = await AuthorizeAndRefreshAsync(cancellationToken);
            }
            catch (TokenResponseException ex) when (IsSavedSignInTurnedDown(ex))
            {
                onReauthenticatingAfterExpiredToken?.Invoke();
                await ForgetThisClientsSignInAsync();
                credential = await AuthorizeAndRefreshAsync(cancellationToken);
            }
        }
        catch (TokenResponseException ex)
        {
            // Google doesn't accept this client, so its saved sign-in can't be used
            // either. Any other error, such as Google being unavailable, keeps it.
            if (ProblemFor(ex) == GoogleSignInProblem.AppCantSignIn)
                await ForgetThisClientsSignInAsync();
            throw new GoogleSignInException(ProblemFor(ex), ex.Message, ex);
        }

        var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", credential.Token.AccessToken);
        return client;
    }

    /// <summary>
    /// Whether a sign-in made with this OAuth client is saved. Only what's saved
    /// is read: Google isn't asked, so a sign-in it would now turn down still counts
    /// until it's next used.
    /// </summary>
    public static bool HasSignIn(EncryptedGoogleTokenStore tokenStore, ClientSecrets oauthClient) =>
        tokenStore.Contains<TokenResponse>(SignInKeyFor(oauthClient));

    // Google gives a refresh token to one OAuth client only, so each sign-in is saved
    // under the client that made it, and another client never tries to use it. Two
    // copies of the app with different clients can share a library, such as the Store
    // app and `dotnet run`: each keeps its own sign-in, and turning one down leaves
    // the other.
    internal static string SignInKeyFor(ClientSecrets oauthClient) => $"user-{oauthClient.ClientId}";

    private Task ForgetThisClientsSignInAsync() => _tokenStore.DeleteAsync<TokenResponse>(SignInKeyFor(_oauthClient));

    // Versions before sign-ins were kept per client saved it as "user". It belongs to
    // no client, so no client can tell whether it's theirs.
    private const string SignInKeyBeforeClients = "user";

    internal static Task ForgetSignInSavedBeforeClientsAsync(IDataStore tokenStore) =>
        tokenStore.DeleteAsync<TokenResponse>(SignInKeyBeforeClients);

    internal static bool IsSavedSignInTurnedDown(TokenResponseException ex) =>
        ex.Error?.Error is "invalid_grant" or "unauthorized_client";

    // invalid_client: Google doesn't accept the app's own OAuth client, which
    // signing in again can't fix.
    internal static GoogleSignInProblem ProblemFor(TokenResponseException ex) =>
        ex.Error?.Error == "invalid_client" ? GoogleSignInProblem.AppCantSignIn : GoogleSignInProblem.SignInAgain;

    /// <summary>
    /// Signing out, first step: forgets the signed-in account, so the next
    /// sign-in can choose another. Returns the grant to pass to
    /// <see cref="RevokeAsync"/>, or null if no sign-in of
    /// <paramref name="oauthClient"/> was saved. Forgetting comes first: a pick
    /// started meanwhile signs in afresh, and its new token isn't the one cleared.
    ///
    /// Only this client's sign-in is forgotten, with the one saved before clients
    /// were kept: another copy of the app sharing the library stays signed in. With
    /// no client to tell which is this one's, every sign-in is forgotten.
    /// </summary>
    public static async Task<string?> ForgetSignInAsync(IDataStore tokenStore, ClientSecrets? oauthClient)
    {
        if (oauthClient is null)
        {
            await tokenStore.ClearAsync();
            return null;
        }
        var token = await tokenStore.GetAsync<TokenResponse>(SignInKeyFor(oauthClient));
        await tokenStore.DeleteAsync<TokenResponse>(SignInKeyFor(oauthClient));
        await ForgetSignInSavedBeforeClientsAsync(tokenStore);
        return token?.RefreshToken ?? token?.AccessToken;
    }

    /// <summary>
    /// Signing out, second step: revokes the app's access at Google, so the
    /// next sign-in asks for consent again. If Google can't be reached, the
    /// access lapses when the refresh token expires or is removed from the
    /// account's third-party connections.
    /// </summary>
    public static async Task RevokeAsync(string grant, CancellationToken cancellationToken = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var _ = await http.PostAsync(RevokeUrl,
                new FormUrlEncodedContent([new("token", grant)]), cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
        }
    }

    private async Task<UserCredential> AuthorizeAndRefreshAsync(CancellationToken cancellationToken)
    {
        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            _oauthClient,
            [PickerScope],
            SignInKeyFor(_oauthClient),
            cancellationToken,
            _tokenStore,
            new BrowserCodeReceiver(_browser));

        // Force the refresh here so a refresh token Google turns down surfaces
        // at this point (where the caller clears and retries),
        // rather than later on the first API call.
        if (credential.Token.IsStale)
            await credential.RefreshTokenAsync(cancellationToken);

        return credential;
    }

    /// <summary>
    /// Loopback OAuth receiver that opens the consent page via
    /// <see cref="BrowserLauncher"/>, so --browser applies to sign-in too
    /// (the stock receiver always uses the system default browser).
    /// </summary>
    private sealed class BrowserCodeReceiver(string? browser) : ICodeReceiver
    {
        // The app can't tell when the sign-in page is closed: it only waits for
        // Google to redirect back. So the wait has a limit.
        private static readonly TimeSpan SignInTimeout = TimeSpan.FromMinutes(5);

        private readonly LocalServerCodeReceiver _receiver = new BrowserOpeningReceiver(browser);

        public string RedirectUri => _receiver.RedirectUri;

        public async Task<AuthorizationCodeResponseUrl> ReceiveCodeAsync(
            AuthorizationCodeRequestUrl url, CancellationToken taskCancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(taskCancellationToken);
            timeout.CancelAfter(SignInTimeout);
            try
            {
                return await _receiver.ReceiveCodeAsync(url, timeout.Token);
            }
            catch (OperationCanceledException) when (!taskCancellationToken.IsCancellationRequested)
            {
                throw new SignInTimeoutException(
                    $"Sign-in wasn't finished in the browser within {SignInTimeout.TotalMinutes:0} minutes. Was its page closed? Try again.");
            }
        }

        private sealed class BrowserOpeningReceiver(string? browser) : LocalServerCodeReceiver
        {
            protected override bool OpenBrowser(string url) => BrowserLauncher.Open(url, browser);
        }
    }

    /// <summary>
    /// Full interactive flow: create a picker session, open it in the browser,
    /// wait for the user to finish selecting, then return the creation
    /// timestamps (UTC) of every picked item. Duplicates are preserved (one
    /// entry per picked photo) so burst frames match one-to-one.
    /// </summary>
    public async Task<List<DateTimeOffset>> PickTimestampsAsync(
        HttpClient client, IProgress<PickerProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var session = await CreateSessionAsync(client, cancellationToken);

        BrowserLauncher.Open(session.PickerUri, _browser);
        progress?.Report(new PickerProgress.OpenedInBrowser(session.PickerUri));

        await PollUntilItemsSetAsync(client, session, progress, cancellationToken);

        return await FetchPickedTimestampsAsync(client, session.Id, progress, cancellationToken);
    }

    private async Task<PickerSession> CreateSessionAsync(HttpClient client, CancellationToken cancellationToken)
    {
        var content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        var response = await client.PostAsync(SessionsUrl, content, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        await ThrowIfFailedAsync(response, json, "create picker session");
        return ParseSession(json);
    }

    private async Task ThrowIfFailedAsync(HttpResponseMessage response, string json, string action)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Google turned the access token down, so this client's saved sign-in no longer counts.
            await ForgetThisClientsSignInAsync();
            throw new GoogleSignInException(GoogleSignInProblem.SignInAgain,
                $"Google turned the sign-in down when trying to {action}: {json}");
        }
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"Failed to {action} ({(int)response.StatusCode}): {json}");
    }

    private async Task PollUntilItemsSetAsync(
        HttpClient client, PickerSession session, IProgress<PickerProgress>? progress, CancellationToken cancellationToken)
    {
        var pollInterval = session.PollInterval ?? TimeSpan.FromSeconds(3);
        var deadline = DateTimeOffset.UtcNow + (session.Timeout ?? TimeSpan.FromMinutes(30));

        while (true)
        {
            await Task.Delay(pollInterval, cancellationToken);
            progress?.Report(new PickerProgress.StillWaitingForDone());

            var response = await client.GetAsync(
                $"{SessionsUrl}/{Uri.EscapeDataString(session.Id)}", cancellationToken);
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            await ThrowIfFailedAsync(response, json, "poll picker session");

            if (ParseSession(json).MediaItemsSet)
                return;

            if (DateTimeOffset.UtcNow > deadline)
                throw new TimeoutException("Timed out waiting for photo selection in the picker.");
        }
    }

    private async Task<List<DateTimeOffset>> FetchPickedTimestampsAsync(
        HttpClient client, string sessionId, IProgress<PickerProgress>? progress, CancellationToken cancellationToken)
    {
        var timestamps = new List<DateTimeOffset>();
        string? pageToken = null;
        int total = 0;

        do
        {
            var url = $"{MediaItemsUrl}?sessionId={Uri.EscapeDataString(sessionId)}&pageSize={PageSize}";
            if (pageToken is not null)
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

            var response = await client.GetAsync(url, cancellationToken);
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            await ThrowIfFailedAsync(response, json, "list picked media items");

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("mediaItems", out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    // Picker items expose the capture time as top-level "createTime".
                    if (item.TryGetProperty("createTime", out var ct) &&
                        DateTimeOffset.TryParse(ct.GetString(), out var dt))
                    {
                        timestamps.Add(dt.ToUniversalTime());
                        total++;
                    }
                }
            }

            progress?.Report(new PickerProgress.PickedItemsRead(total));
            pageToken = root.TryGetProperty("nextPageToken", out var npt) ? npt.GetString() : null;
        } while (pageToken is not null);

        return timestamps;
    }

    // --- session parsing -----------------------------------------------------

    private record PickerSession(
        string Id, string PickerUri, bool MediaItemsSet,
        TimeSpan? PollInterval, TimeSpan? Timeout);

    private static PickerSession ParseSession(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string id = root.GetProperty("id").GetString()!;
        string pickerUri = root.TryGetProperty("pickerUri", out var pu) ? pu.GetString() ?? "" : "";
        bool set = root.TryGetProperty("mediaItemsSet", out var ms) && ms.GetBoolean();

        TimeSpan? pollInterval = null, timeout = null;
        if (root.TryGetProperty("pollingConfig", out var pc))
        {
            if (pc.TryGetProperty("pollInterval", out var pi))
                pollInterval = ParseDuration(pi.GetString());
            if (pc.TryGetProperty("timeoutIn", out var to))
                timeout = ParseDuration(to.GetString());
        }

        return new PickerSession(id, pickerUri, set, pollInterval, timeout);
    }

    // Google Duration strings look like "5s" or "3.500s".
    private static TimeSpan? ParseDuration(string? s)
    {
        if (string.IsNullOrEmpty(s) || !s.EndsWith('s')) return null;
        return double.TryParse(s[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var secs)
            ? TimeSpan.FromSeconds(secs)
            : null;
    }
}

// Google sign-in waited too long for the browser: not the picker's own timeout.
public sealed class SignInTimeoutException(string message) : TimeoutException(message);

public enum GoogleSignInProblem
{
    // The sign-in was turned down or didn't finish: signing in again fixes it.
    SignInAgain,
    // Google doesn't accept the app's own OAuth client: signing in again won't help.
    AppCantSignIn,
}

// Google turned the sign-in down. The message is Google's, in English, for a report.
public sealed class GoogleSignInException(GoogleSignInProblem problem, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public GoogleSignInProblem Problem { get; } = problem;
}

public abstract record PickerProgress
{
    public sealed record OpenedInBrowser(string PickerUri) : PickerProgress;

    public sealed record StillWaitingForDone : PickerProgress;

    public sealed record PickedItemsRead(int CountSoFar) : PickerProgress;
}
