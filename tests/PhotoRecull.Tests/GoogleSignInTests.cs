using System.Net;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Responses;
using Microsoft.Data.Sqlite;
using PhotoRecull.Core;
using PhotoRecull.Core.Storage;

namespace PhotoRecull.Tests;

// A sign-in belongs to the OAuth client that made it, and one Google turns down is cleared.
public class GoogleSignInTests : IDisposable
{
    private static readonly ClientSecrets ThisApp = new() { ClientId = "this-app.apps.googleusercontent.com", ClientSecret = "a" };
    private static readonly ClientSecrets AnotherApp = new() { ClientId = "another-app.apps.googleusercontent.com", ClientSecret = "b" };
    private static readonly TokenResponse Token = new() { AccessToken = "access", RefreshToken = "refresh" };

    private readonly string _folder = Directory.CreateTempSubdirectory("photorecull-signin-").FullName;
    private readonly AppStateDatabase _database;
    private readonly SqliteGoogleTokenStore _tokenStore;

    public GoogleSignInTests()
    {
        _database = new AppStateDatabase(Path.Combine(_folder, "photorecull.db"));
        _tokenStore = new SqliteGoogleTokenStore(_database);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private Task SignInWith(ClientSecrets oauthClient) =>
        _tokenStore.StoreAsync(GooglePhotosPickerClient.SignInKeyFor(oauthClient), Token);

    [Fact]
    public async Task ASignIn_CountsOnlyForTheClientThatMadeIt()
    {
        await SignInWith(AnotherApp);

        Assert.True(GooglePhotosPickerClient.HasSignIn(_tokenStore, AnotherApp));
        Assert.False(GooglePhotosPickerClient.HasSignIn(_tokenStore, ThisApp));
    }

    [Fact]
    public async Task ASignInSavedBeforeSignInsWereKeptPerClient_DoesntCount()
    {
        await _tokenStore.StoreAsync("user", Token);

        Assert.False(GooglePhotosPickerClient.HasSignIn(_tokenStore, ThisApp));
    }

    [Fact]
    public async Task ASignInSavedBeforeSignInsWereKeptPerClient_IsForgotten_KeepingEachClientsOwn()
    {
        await _tokenStore.StoreAsync("user", Token);
        await SignInWith(ThisApp);
        await SignInWith(AnotherApp);

        await GooglePhotosPickerClient.ForgetSignInSavedBeforeClientsAsync(_tokenStore);

        Assert.Null(await _tokenStore.GetAsync<TokenResponse>("user"));
        Assert.True(GooglePhotosPickerClient.HasSignIn(_tokenStore, ThisApp));
        Assert.True(GooglePhotosPickerClient.HasSignIn(_tokenStore, AnotherApp));
    }

    [Theory]
    [InlineData("invalid_grant", true)]
    [InlineData("unauthorized_client", true)]
    [InlineData("invalid_client", false)]
    [InlineData("access_denied", false)]
    public void ASavedSignInIsClearedAndMadeAgain_OnlyWhenGoogleTurnsThatSignInDown(string error, bool isTurnedDown) =>
        Assert.Equal(isTurnedDown, GooglePhotosPickerClient.IsSavedSignInTurnedDown(TokenError(error)));

    [Theory]
    [InlineData("invalid_grant", GoogleSignInProblem.SignInAgain)]
    [InlineData("unauthorized_client", GoogleSignInProblem.SignInAgain)]
    [InlineData("access_denied", GoogleSignInProblem.SignInAgain)]
    [InlineData("invalid_client", GoogleSignInProblem.AppCantSignIn)]
    public void OnlyARejectedAppClient_IsAProblemSigningInAgainCantFix(string error, GoogleSignInProblem expected) =>
        Assert.Equal(expected, GooglePhotosPickerClient.ProblemFor(TokenError(error)));

    [Fact]
    public async Task AnAccessTokenGoogleTurnsDown_ClearsThatClientsSignIn_AndNoOtherClients()
    {
        await SignInWith(ThisApp);
        await SignInWith(AnotherApp);
        var picker = new GooglePhotosPickerClient(ThisApp, _tokenStore);
        using var http = new HttpClient(new AlwaysUnauthorized());

        var ex = await Assert.ThrowsAsync<GoogleSignInException>(() => picker.PickTimestampsAsync(http));

        Assert.Equal(GoogleSignInProblem.SignInAgain, ex.Problem);
        Assert.False(GooglePhotosPickerClient.HasSignIn(_tokenStore, ThisApp));
        Assert.True(GooglePhotosPickerClient.HasSignIn(_tokenStore, AnotherApp));
    }

    private static TokenResponseException TokenError(string error) =>
        new(new TokenErrorResponse { Error = error });

    private sealed class AlwaysUnauthorized : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") });
    }
}
