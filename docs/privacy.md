---
title: Privacy Policy
---

# Privacy Policy

*Effective date: 1 December 2026*

PhotoRecull is open-source software that runs entirely on your own computer. It has no
servers, no accounts and no analytics. This policy explains what data it accesses and what
it does with it.

## In short

- PhotoRecull reads only the **capture time** of the Google Photos items you select.
- That data stays on your computer. It's never sent to the developer or anyone else. Only if
  you turn on the library backup does a copy go to a folder of yours, such as your OneDrive.
- PhotoRecull only talks to Google, to sign you in and to read the items you picked, and,
  in the Microsoft Store app, to the Microsoft Store, to check whether you've bought it.
- The sign-in token Google issues is encrypted on your computer.

## Data from your Google account

**What it accesses.** PhotoRecull asks for one permission:
`https://www.googleapis.com/auth/photospicker.mediaitems.readonly`. It lets the app read
only the items **you select** in the Google Photos Picker. PhotoRecull can't see the rest of
your library, your albums, or anything else in your Google account.

**What it uses.** For each selected item, Google returns basic information such as its
capture time and file name. PhotoRecull uses only the **capture time**, and ignores the
rest. It doesn't download your photos from Google.

**Why.** The capture times are compared with photos in the folders you choose (for example,
your OneDrive Camera Roll) to find copies of photos you've deleted from Google Photos.

**Where it's stored.** On your computer only:

- **Windows app:** the capture times, with the date range and when you picked them, and the
  encrypted sign-in token Google issues, in the app's database (`photorecull.db` in
  `%LOCALAPPDATA%\PhotoRecull`), together with your settings and cleanup history.
- **Command-line app:** the capture times in a cache file (for example `2026-08.json`) in
  the folder you run it from, and the encrypted sign-in token in a `token_store_picker`
  folder next to the app.

You can delete these files at any time.

**The library backup, unless you turn it off.** The Windows app can keep a copy of its database, with
your cleanups, history, settings and those capture times, so you can carry on from another PC.
With OneDrive on your PC, Setup shows it turned on, and nothing is copied before you finish
Setup. You can untick it there, or turn it off or on in **Settings**. The app writes the copy to a folder on
your computer: `Apps\PhotoRecull` in your OneDrive, or another you choose. If that folder is
synced, as OneDrive's is, its provider stores the copy in your account under its own terms;
PhotoRecull itself sends nothing. The Google sign-in token is never in the copy. The copy also
holds the names of your PCs, the paths of your photos and a scrambled (hashed) id of your
OneDrive account, so a restored library can find them.
When PhotoRecull is installed on another PC, or again on this one, it finds the copy in your
OneDrive and carries on from it; **Start over** in Settings gives you an empty library.
Turning the backup off leaves the last copy there; **Delete backup** in Settings removes it.

**Sharing.** PhotoRecull doesn't share, sell or transfer Google user data to anyone. The library
backup is a copy for you, in a folder of yours.

**Limited Use.** PhotoRecull's use and transfer of information received from Google APIs
adheres to the
[Google API Services User Data Policy](https://developers.google.com/terms/api-services-user-data-policy),
including the Limited Use requirements.

**Revoking access.** You can remove PhotoRecull's access at any time in your
[Google Account](https://myaccount.google.com/connections). In the Windows app,
**Settings → Sign out** deletes the sign-in token from your computer and asks Google to
revoke the app's access. For the command-line app, deleting the `token_store_picker` folder
signs it out on your computer.

## How your data is protected

PhotoRecull protects Google user data with these security measures:

- **No servers.** Google user data is never sent to the developer or anyone else. It stays on
  your computer unless you turn on the library backup, which puts the capture times, never the
  sign-in token, in a folder you choose.
- **Encryption in transit.** PhotoRecull connects only to Google, always over HTTPS (TLS).
- **Encryption at rest.** The sign-in token Google issues, the data that could be used to
  access your Google account, is encrypted with Windows Data Protection (DPAPI) for your
  Windows user account before it's saved. Another user of the computer, or anyone with a
  copy of the file, can't use it.
- **Access limited to your Windows account.** The Windows app keeps its data in your Windows
  user profile, which other standard users of the computer can't open.
- **Least access.** PhotoRecull asks only for read-only access to the items you select, and
  keeps only their capture times. It never sees your other photos, and never downloads a
  photo, your name, your email address or your contacts.
- **You stay in control.** In the Windows app, signing out deletes the token and asks Google
  to revoke PhotoRecull's access. You can also remove that access in your Google Account, and
  delete the stored data at any time.
- **Open to review.** PhotoRecull's source code is public, so anyone can check how it handles
  your data.

## Files on your computer

PhotoRecull reads the folders you point it to: file names and photo metadata such as capture
time and camera make and model. It creates thumbnails for a review report saved on your
computer. The Windows app also keeps thumbnails there: a few for each cleanup's cover, and
those of a cleanup under review until it's finished or discarded. **Settings** can clear
them at any time. PhotoRecull moves or deletes files only when you explicitly choose to stage or delete them.

## Microsoft Store purchases

The Windows app from the Microsoft Store asks the Microsoft Store whether you've bought it,
and its **Buy** button opens the Store's own purchase window. Windows does both, with the
Microsoft account you use in the Store; PhotoRecull only learns whether the app is bought
and its price. It sends the Store nothing about your photos, folders or Google account.
Payment and billing are handled by Microsoft, under the
[Microsoft Privacy Statement](https://privacy.microsoft.com/privacystatement).

## Command-line app and builds from source

The Windows app from the Microsoft Store signs in through PhotoRecull's own Google OAuth
client, so there's nothing to set up. The command-line app, and the Windows app built from
source, sign in through a Google Cloud project and OAuth client you create yourself (see
[Setup](SETUP.md)). Google's handling of that project is covered by Google's own privacy
policy. What PhotoRecull reads and stores is the same either way.

## Reporting a problem

The Windows app's **Settings → Report a problem** opens a bug report, a translation fix or an
idea outside the app: as a new issue on GitHub, in your browser, or as a new email to
[photorecull-support@googlegroups.com](mailto:photorecull-support@googlegroups.com), in your
mail app. PhotoRecull sends nothing itself. A report goes to GitHub or by email only when you
send it there, and contains what you saw in it before sending.

To help find the problem, PhotoRecull fills in:
- the app's version, and whether it's the Microsoft Store app or built from source;
- the Windows version, and the app's display language;
- for each backup folder, whether it's in OneDrive, on a network folder or on your computer,
  and which photos it includes (iPhone, iPhone and Android, or all);
- if the app crashed the last time it ran: its version then, the date, and the error's type,
  code and place in the program. After a crash, the app offers to report it when it next
  starts. The full error stays on your computer, in the app's data folder.

It never fills in folder paths, file names, photo metadata, your Google account, or anything
from the app's database.

On GitHub, a report is public and held by GitHub under the
[GitHub Privacy Statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).
By email, it goes to PhotoRecull's support group on Google Groups, whose conversations only
the developer can read.

## Changes

Changes to this policy are published on this page with a new effective date. The full
history is on [GitHub](https://github.com/mykolad/photo-recull/commits/master/docs/privacy.md).

## Contact

Questions: email [photorecull-support@googlegroups.com](mailto:photorecull-support@googlegroups.com),
or open an issue at
[github.com/mykolad/photo-recull/issues](https://github.com/mykolad/photo-recull/issues).
