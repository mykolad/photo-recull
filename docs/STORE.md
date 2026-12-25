# Publishing to the Microsoft Store

The Windows app ships as an MSIX package. Normal builds stay unpackaged, so
`dotnet run` keeps working; a Store build adds `-p:PhotoRecullPackage=true`.

## One-time setup (the publisher does these)

1. **Store developer account.** Register at
   [storedeveloper.microsoft.com](https://storedeveloper.microsoft.com/en-US/onboarding)
   with your Microsoft personal account, as an **Individual developer** (free; the Store
   shows your own name as the publisher). It verifies your identity with a government ID
   and a selfie. Partner Center's own Programs page doesn't open Apps and games for an
   individual.
   - *"Your account is in a deactivated state"* means the Microsoft account has an old
     Partner Center registration that lapsed. Email reportap@microsoft.com to reactivate
     it, with the account's email and its Seller ID (Account settings › Identifiers).
2. **Reserve the name.** In Partner Center: Apps and games › New product › MSIX or PWA app ›
   reserve **PhotoRecull**.
3. **Product identity** (done). Product management › Product identity shows three values,
   and `src/PhotoRecull.App/Package.appxmanifest` has them:
   - `Package/Identity/Name`: `53119mykolad.PhotoRecull`
   - `Package/Identity/Publisher`: `CN=15C476D5-4965-4FA2-9B11-2A4E6839B433`
   - `Package/Properties/PublisherDisplayName`: `mykolad`

   The package family name is `53119mykolad.PhotoRecull_brc5zbkqaxtwe`. They're public
   (every Store listing shows them), so they belong in the repository.
4. **Google OAuth client for the Store build.** The repository secrets
   `PHOTORECULLGOOGLECLIENTID` and `PHOTORECULLGOOGLECLIENTSECRET` hold the Desktop OAuth
   client that Store builds have built in. The package workflow fails if they're missing.
5. **Google consent screen in production and verified** (done 20 November 2026). Google
   Cloud Console › Google Auth Platform › Audience shows *In production*, and the
   Verification centre shows the branding and data access verified, so users see
   PhotoRecull's name and logo with no "unverified app" warning. Adding a scope, or
   changing the app's name or logo, needs a new verification. The consent screen links
   to the [privacy policy](https://photorecull.com/privacy) and
   [terms](https://photorecull.com/terms) on `photorecull.com`, a domain verified in
   Search Console: Google rejected `mykolad.github.io` as a homepage.

## Paid, with a free trial

The Store build is a paid app with an unlimited free trial; every other build (`dotnet run`,
a fork, the command-line app) is the open-source app and is never limited. The Store build
gets its license from the Microsoft Store (`Services/LicenseSources/StoreLicenseSource.cs`),
which `-p:PhotoRecullPackage=true` compiles in instead of the open-source one.

- **What the trial does:** picking, scanning and review without limit. Stage and Delete work
  in one cleanup, the first one a stage or delete starts in, which stays free to finish
  (deleting what it staged, moving photos back, Run again). Stage or Delete in any other
  cleanup asks the user to buy first; nothing moves until they do.
  The rule is `PhotoRecull.Core.Licensing.TrialAllowance`. Which cleanup is the free one
  comes from when its first stage or delete started (saved with the cleanup), so picking
  again, or runs after a purchase that was refunded, never move it. Deleting from Review
  staged asks too; moving photos back never does.
- **How the app knows:** `Services/StoreLicense.cs` holds what a trial may do, and asks the
  build's license source. The Store build's, `StoreLicenseSource`, asks the Store for the
  app's license (`StoreContext.GetAppLicenseAsync`): bought means active and not a trial. Its **Buy**
  buttons, in the purchase prompt and in Settings › PhotoRecull, open the Store's own
  purchase window. If the Store can't be asked at all, the app treats itself as bought,
  rather than hold back someone who paid.
- **Uninstalling** deletes the app's database, so a reinstall gets a new free cleanup. That's
  accepted: it's one month at a time, and the cleanups' history goes with it.
- **Trying the screens without the Store:** run a build from source with the environment
  variable `PHOTORECULL_SIMULATE_TRIAL=1`. It acts as a trial with a made-up price, and its
  Buy succeeds after half a second:
  ```powershell
  $env:PHOTORECULL_SIMULATE_TRIAL = '1'; dotnet run --project src/PhotoRecull.App
  ```
- **Testing the trial in the Store build:** the same variable makes the Store build act as
  unbought, whatever its license says: on a PC or account that already owns the app, or
  with a package registered from the build output. Its price and Buy stay the Store's own,
  so the variable can only hold the app back, never unlock it. Set it for the user, then
  start PhotoRecull from the Start menu:
  ```powershell
  [Environment]::SetEnvironmentVariable('PHOTORECULL_SIMULATE_TRIAL', '1', 'User')
  ```
  Remove it afterwards with the same command and `$null` in place of `'1'`.

## Build the package

On GitHub: Actions › **Store package** › Run workflow, with a version like `1.0.0`. Or
push a tag `v1.0.0`. The workflow stamps the version (the Store wants the fourth part to
be 0), builds an x64 and an Arm64 package with the built-in Google client, bundles them
into `PhotoRecull_<version>.msixbundle`, and uploads the bundle as an artifact. Upload the
bundle: the Store gives each PC only the package for its architecture, so Windows on Arm
runs PhotoRecull natively. The bundle is a zip, so either package can be taken out of it
if needed.

Locally, with the client in `GoogleOAuthClient.local.props`, one architecture at a time
(`x64` or `ARM64`):

```bash
dotnet build src/PhotoRecull.App -c Release -p:Platform=x64 -p:PhotoRecullPackage=true
```

The package lands in `artifacts/store/`.

## Try the package before uploading

The Store signs what you upload, so the built package isn't signed, and Windows won't
install an unsigned package, even in Developer Mode (error `0x800B010A`). There are two
ways to run it.

### Your library is shared with `dotnet run`

A packaged app's new files in `AppData` go to its own folder,
`%LOCALAPPDATA%\Packages\53119mykolad.PhotoRecull_…\LocalCache`, but files and folders
already in `AppData` are used in place. So on a PC that has run `dotnet run`, the
installed app opens that copy's library, `%LOCALAPPDATA%\PhotoRecull`: its cleanups, its
settings and its Google sign-in. Whatever you do in the installed app happens to that
library, and the trial counts its cleanups.

To start at Setup the way a new customer does, close PhotoRecull and set the library aside:

```powershell
Rename-Item "$env:LOCALAPPDATA\PhotoRecull" PhotoRecull.dev
```

When you're done, uninstall PhotoRecull, which deletes the library it made, then put
yours back:

```powershell
Rename-Item "$env:LOCALAPPDATA\PhotoRecull.dev" PhotoRecull
```

### The workflow's bundle, signed with a test certificate

This tests exactly what you'll upload, with the built-in Google client.

1. Download the **store-package** artifact from the workflow run and unzip it.
2. Make a test certificate with the package's publisher name, and sign a copy of the
   bundle with it. `signtool` comes with the Windows SDK; a build of the package also
   leaves one in the NuGet cache.
   ```powershell
   $bundle = "$env:USERPROFILE\Downloads\store-package\PhotoRecull_1.0.0.0.msixbundle"
   $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=15C476D5-4965-4FA2-9B11-2A4E6839B433' -FriendlyName 'PhotoRecull local test' -KeyUsage DigitalSignature -CertStoreLocation Cert:\CurrentUser\My -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}') -NotAfter (Get-Date).AddDays(30)
   Export-Certificate -Cert $cert -FilePath "$env:TEMP\PhotoRecull-test.cer"
   $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin", "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue | Where-Object { $_.Directory.Name -eq 'x64' } | Select-Object -Last 1
   $signed = $bundle -replace '\.msixbundle$', '-test-signed.msixbundle'
   Copy-Item $bundle $signed
   & $signtool.FullName sign /fd SHA256 /sha1 $cert.Thumbprint $signed
   ```
3. Trust the certificate. This needs an administrator prompt:
   ```powershell
   Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-Command', "Import-Certificate -FilePath '$env:TEMP\PhotoRecull-test.cer' -CertStoreLocation Cert:\LocalMachine\TrustedPeople"
   ```
4. Install it: `Add-AppxPackage $signed`. Windows installs only this PC's architecture from
   the bundle. It needs the Windows App SDK runtime, which the Store installs with the app;
   if Windows says it's missing, install the Windows App SDK runtime from Microsoft, or
   build the package locally once (below), which leaves it in `artifacts\store`.
5. Afterwards, uninstall PhotoRecull and remove the certificate. Uninstall it before
   installing from the Store too: both copies have the same name and version, so the Store
   could take the test copy for its own.
   ```powershell
   Start-Process powershell -Verb RunAs -Wait -ArgumentList '-NoProfile', '-Command', "Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object { `$_.Subject -eq 'CN=15C476D5-4965-4FA2-9B11-2A4E6839B433' -and `$_.Issuer -eq `$_.Subject } | Remove-Item"
   Get-ChildItem Cert:\CurrentUser\My | Where-Object FriendlyName -eq 'PhotoRecull local test' | Remove-Item
   ```

### A local build, registered from its folder

This needs `GoogleOAuthClient.local.props`, or a `credentials.json` chosen in Setup.

1. Turn on **Developer Mode** (Settings › System › For developers).
2. Build the package as above, for this PC's architecture (`x64`, or `ARM64` on Windows on
   Arm). The package depends on the Windows App SDK runtime, which the Store installs with
   the app; locally, install it once from the build output. Set `$arch` to the platform
   you built:
   ```powershell
   $arch = 'x64'   # or 'arm64'
   Get-ChildItem artifacts\store -Recurse -Filter Microsoft.WindowsAppRuntime.2.msix | Where-Object { $_.Directory.Name -eq $arch } | ForEach-Object { Add-AppxPackage $_.FullName }
   ```
3. Register the build output in PowerShell. With
   `dotnet build` the layout is in the `win-x64` (or `win-arm64`) folder itself; a Visual Studio build may
   put it in an `AppX` subfolder, so this finds whichever there is:
   ```powershell
   $manifest = Get-ChildItem src\PhotoRecull.App\bin\$arch\Release -Recurse -Filter AppxManifest.xml | Select-Object -First 1
   Add-AppxPackage -Register $manifest.FullName
   ```
4. Start PhotoRecull from the Start menu. It starts at Setup only if there's no `dotnet run`
   library (see above).
5. Remove it afterwards: Settings › Apps › Installed apps › PhotoRecull › Uninstall.

Then go through the release checklist below.

## Release checklist

Before each submission, on the package built for it. Use the demo library or a test
account where a step stages or deletes. A failure here is a fix before publishing; anything
smaller can be a follow-up issue.

**Setup and sign-in**
- [ ] A fresh install starts at Setup. The source comes first: Google Photos, where signing
      in can wait, or a folder with a Google Takeout export (its `.zip` files, or extracted).
- [ ] Then the backup folders: OneDrive's Camera Roll is offered when it's on this PC, and
      several folders can be added and removed. **Finish setup** needs one at least, all of
      them found, and none inside another.
- [ ] With a Takeout folder chosen in Setup, New cleanup starts on *Use a Google Takeout
      export* and reads that folder at once; **Change…** there chooses another.
- [ ] While an export is read, the page shows how many of its `.zip` files are done. The
      cleanup's range ends the day before the export was made, not today.
- [ ] With the library backup on (ticked in Setup when OneDrive is on the PC), a change is in
      `Apps\PhotoRecull` in OneDrive within a minute, and on closing the app.
- [ ] On another PC, or a new Windows user, the first start finds that backup and skips Setup:
      cleanups, history and settings come back, Google asks to sign in, and backup folders in
      another place are asked for. A change made there shows on the first PC at its next start.
- [ ] Settings › **Start over** opens Setup with an empty library, leaves the backup alone, and
      Setup offers **Restore**. Finishing with the backup ticked asks which library to use.
- [ ] With changes on both PCs, PhotoRecull asks which library to use and saves nothing before.
- [ ] Google sign-in shows PhotoRecull's verified name and logo, with no "unverified app"
      warning. Settings › Sign out, then signing in again, works.
- [ ] Each entry under *Connected* in the sidebar opens Settings at that item, from Library
      and with Settings already open. A target's folder hint gives its photos' years (a
      OneDrive Camera Roll with old year folders: up to this year, not only theirs).

**A cleanup with the Photos Picker**
- [ ] New cleanup › *Select them in Google Photos*: the picker opens in the chosen browser,
      the pick is read, and the suggested range matches it.
- [ ] The range's From and To show dates in the regional format, and the calendar starts on
      the region's first day of the week.
- [ ] In Library, clicking anywhere on a cleanup's card opens it; **Discard** asks first.
- [ ] Scan, then Review: bursts are stacked, Live Photos go with their video, **Keep** works.
- [ ] Review opens on *All*, with *In your pick* only on burst frames; *To remove* shows only
      photos that go. After **Keep**, a photo is under *Staying*, where it can be undone.
- [ ] In Review, choosing *iPhone*, *Android* or *Everything* changes the photos, the counts and
      the buttons without a new scan, and the choice is still there on reopening the cleanup.
- [ ] After a scan, Review shows *Preparing thumbnails* with a thin bar; meanwhile scrolling
      works, and once it's done, photos show at once. Leaving Review or closing the app
      midway works, and it goes on from there the next time.
- [ ] Once a cleanup is finished or discarded, its folder in `thumbnails\review` in the app's
      data folder is gone after opening Library.
- [ ] Scrolled down in Review, opening and stacking a burst keeps the timeline in place.
- [ ] A card's folder button, and F in the preview, open File Explorer with the photo
      selected, for a OneDrive photo and a NAS photo.
- [ ] A OneDrive screenshot kept in Google Photos isn't offered for removal.
- [ ] With online-only OneDrive photos: only photos from the range (give or take a day) are
      downloaded; others, and videos, stay online-only.
- [ ] Continue and Run again reuse the saved pick; Pick again replaces it.

**After a crash**
- [ ] End PhotoRecull in Task Manager and start it: it says it closed unexpectedly, and
      **Report a problem** shows the crash in the details. Closed normally (also during a
      scan or while Review loads pictures), or after Windows
      restarts or the app is updated, it says nothing.
- [ ] After a crash more than a minute after its start, Windows opens the app again.

**A cleanup with a Google Takeout export** (see #63 for checking the export itself)
- [ ] With a Takeout folder chosen in Setup, New cleanup starts on *Use a Google Takeout
      export*; with Google Photos chosen, it and Setup offer the browser to use.
- [ ] After a Takeout pick, **Pick again** reads the same export; **Pick again in Google
      Photos** (Review's **⋯** menu) opens the browser.
- [ ] Review's yellow warnings close with their X and stay closed after a **Keep**.
- [ ] With VLC as the default player, videos show a picture, not its icon.
- [ ] New cleanup › *Use a Google Takeout export*: no browser opens; **Choose export** ›
      *.zip files* reads every chosen `.zip`, then says how many files of which type it
      analyzed and skipped. **Continue** saves the pick, and the toast gives the number of
      photos.
- [ ] The same with *the folder it was extracted to*.
- [ ] While it reads, **Cancel** stops it and goes back (or to the saved pick).
- [ ] With a `.zip` on a network drive that's disconnected, or a damaged photo `.json`, it
      lists what couldn't be read and saves nothing. **Try again** reads only those once the
      drive is back; **Skip and continue** goes on and the toast says how many were skipped;
      **Cancel** goes back.
- [ ] An export with other Google products (Maps, Fit) reads without a problem.
- [ ] An export without Google Photos shows an error and saves nothing; *Select in Google
      Photos instead* opens the picker.
- [ ] From the browser's picker screen, *Or use a Google Takeout export* stops waiting for
      the browser and reads the export.
- [ ] A saved pick's screen offers **Use a Google Takeout export** too.
- [ ] The range: a first cleanup suggests the whole library; a later one starts after the
      last cleanup. A range of a year or more scans and reviews at a usable speed (note how
      long, and the number of photos). Scrolling *All* from top to bottom, with photos and
      videos, never ends the app, and Task Manager shows it well under 1 GB afterwards.
- [ ] For a month you know, the candidates match those of a pick of the same month.

**Stage, delete, history**
- [ ] Stage, Review staged (move back, delete), History. History's **Remove** asks first.
- [ ] Delete from a local folder goes to the Recycle Bin; from a NAS, the warning shows and
      the result offers the NAS's recycle-bin folder.

**The paid app and its trial**
- A package registered this way has no Store license, so it may act as an unbought trial;
  if it acts as bought, set `PHOTORECULL_SIMULATE_TRIAL` (above).
- [ ] As a trial, the first cleanup stages and deletes with no prompt.
- [ ] Stage, Delete, Retry failed and Review staged's Delete in a second cleanup ask to buy.
      Buy fails with a message in the app's language (the app isn't in the Store yet), and
      nothing is staged or deleted. **Not now** leaves the cleanup as it was.
- [ ] Settings › PhotoRecull shows the trial, the free cleanup and a Buy button.

**Everywhere**
- [ ] Light and dark theme; window resized narrow and wide. The ends of Settings and History
      aren't cut off.
- [ ] Windows on Arm, if you have one: the Arm64 package runs.

**The site** (photorecull.com, from `master`)
- [ ] Home page in light and dark, on a phone; the top bar's links, Pricing, Questions and
      Guides.
- [ ] The privacy policy and terms describe the current app.

**After publishing**, with the Store's copy: install it on a PC (or Microsoft account) that
hasn't bought it, use the free cleanup, then buy from the prompt in a second one.
Partner Center's promotional codes let you try a purchase without paying. Then replace
"Coming soon" on the site with the Store badge (#61).

## Submission

In Partner Center, create a submission for PhotoRecull:

- **Pricing and availability:**
  - **Pricing:** Base price **9.99 EUR** (or a launch price, such as 5.99 EUR, scheduled to
    end, under Sale pricing). Partner Center sets the other markets' prices from it.
  - **Free trial:** **Unlimited**. The app itself limits the trial to one cleanup's stage
    and delete; a time limit would end the free scan and review too.
  - **Markets:** as you like.
- **Properties:**
  - Category: *Photo & video*.
  - Privacy policy URL: `https://photorecull.com/privacy`.
  - Website: `https://photorecull.com/`.
  - Support contact: an email address or the repository's issues page.
- **Age ratings:** the questionnaire. PhotoRecull has no user-generated content, chat or
  location sharing, so it should rate for everyone. Its only purchase is buying the app
  itself through the Store, with no in-app purchases (add-ons): answer the purchases
  questions that way.
- **Packages:** upload the `.msixbundle` from the workflow.
- **Store listing (English):** see below. Screenshots must be 1366×768 or larger. Use the
  demo library of Unsplash photos, as the website does, never your own photos: the site's
  `docs/assets/screenshots/review.jpg` and `library.png` qualify; add Review staged and
  History taken the same way (still to do).
- **Store listings (German, Ukrainian, Estonian):** the package declares these languages, so
  Partner Center offers a listing for each. Their text is in
  [STORE-LISTINGS.md](STORE-LISTINGS.md). Until each has screenshots in its language, the
  English screenshots can be reused.
- **Submission options › Restricted capabilities:** the package uses `runFullTrust`, which
  every desktop (Win32) app needs. Partner Center may ask why: *"PhotoRecull is a desktop
  app that reads, moves and deletes photos in folders the user chooses, such as a OneDrive
  Camera Roll or a folder on a NAS."*

## Store listing text

**Product name:** PhotoRecull

**Short description:**
Deleted it from Google Photos? PhotoRecull removes it from OneDrive, your NAS and your other backups too.

**Description:**

> Your iPhone backs up to Google Photos and to OneDrive, a NAS or another folder. You tidy
> up in Google Photos, but every photo you delete there stays in your other copies, and over
> the years they fill up with photos you already culled. PhotoRecull finds them.
>
> Pick the photos you still have in Google Photos, for a month or any date range, in
> Google's own Photos Picker. PhotoRecull scans your backup folders for the same days,
> matches photos by their capture time, and shows the ones you deleted from Google Photos
> in a timeline, dimmed and ready to remove. Bursts are stacked, Live Photos stay with their
> video, and the same photo in two backups shows once.
>
> Nothing is removed without you: move the photos to a stage folder for a last look, keep
> any you want, then delete them. PhotoRecull uses the Recycle Bin when Windows can, and
> History records every stage and delete.
>
> Everything runs on your PC. PhotoRecull reads only the capture times of the photos you
> pick in Google Photos; it never downloads or changes them, and has no servers or
> analytics.
>
> Try it free: pick, scan and review as much as you like, and stage and delete in your first
> cleanup. Buy PhotoRecull once to clean up every month after: no subscription, and it can
> pay for itself in the storage it frees. PhotoRecull is open source, and buying it
> supports its development.

**Features:**
- Finds copies of photos you deleted from Google Photos in your other backups
- Works with OneDrive's Camera Roll, Synology Photos or another NAS, or any folder
- One timeline for the whole range, with the photos to remove dimmed
- Bursts stacked like in Google Photos; Live Photos kept with their video
- Stage first, review, then delete; move back anything you want to keep
- iPhone and Android photos by default; other cameras' photos are left alone unless you choose them
- Clean up photos, videos or both
- History of every stage and delete
- Runs on your PC: only capture times are read from Google Photos
- Or use a Google Takeout export: your whole library, nothing to select
- Free trial: scan and review without limit, and clean up your first month

**Search terms:** Google Photos, OneDrive, Synology Photos, NAS, backup, cleanup, iPhone

(Partner Center takes up to seven.)

## Later

- Releases need a higher version each time (1.0.1, 1.1.0, …).
