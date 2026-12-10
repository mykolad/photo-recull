using PhotoRecull.Core;

namespace PhotoRecull.App.Localization;

// What to tell the user when Google turns the sign-in down: Google's own error is
// in English and names an OAuth error code, which means nothing to them.
internal static class GoogleSignInText
{
    public static string For(GoogleSignInProblem problem) => problem switch
    {
        GoogleSignInProblem.AppCantSignIn => AppText.Strings.Get("SignIn_AppCantSignIn"),
        _ => AppText.Strings.Get("SignIn_SignInAgain"),
    };
}
