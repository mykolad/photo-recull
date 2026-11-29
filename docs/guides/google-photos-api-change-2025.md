---
title: "Google Photos API change (2025): why apps can't read your library"
description: Since 31 March 2025, apps can no longer read your whole Google Photos library. What changed, what the Photos Picker does instead, and what it means for backup tools.
---

# Google Photos API change (2025): why apps can't read your library

Until 31 March 2025, an app you allowed could read your whole Google Photos library through
the Google Photos Library API. Google then removed that permission (the
`photoslibrary.readonly` scope). Apps that relied on it now get `403 PERMISSION_DENIED`, and
many sync and backup tools stopped working.

## What replaced it

The **Google Photos Picker API**. Instead of an app reading your library, you choose photos
in Google's own picker, in your browser, and the app sees only the ones you chose. It's
better for privacy: an app can't look through photos you didn't pick.

The catch: an app can no longer find out by itself what's in your library. If it needs to
know, you have to show it, by selecting the photos.

## What it means for PhotoRecull

[PhotoRecull](../) finds the copies, in OneDrive or on a NAS, of photos you deleted from
Google Photos. To do that it needs to know which photos you **kept**, so you select them in
the Photos Picker, a month at a time:

- It reads only the capture time of the photos you select, never the photos themselves.
- It remembers each pick, so later runs don't ask again.
- Anything you forgot to select shows up in the review, where you press **Keep**.

The command-line version can also read a [Google Takeout](https://takeout.google.com)
export of your library instead, so there's nothing to select:
[see Usage](../USAGE.md#google-takeout-instead-of-picking).
