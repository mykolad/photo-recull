---
title: Synology Photos keeps the photos you deleted from Google Photos
description: Photos deleted in Google Photos stay in your Synology NAS backup. Why that happens, and how to remove the stale copies safely.
---

# Synology Photos keeps the photos you deleted from Google Photos

Synology Photos' mobile app backs up your iPhone to your NAS, in a folder such as
`\\nas\home\Photos\MobileBackup\iPhone`, sorted into a folder per month. If Google Photos
also backs up your iPhone, you probably tidy up there: delete the blurry shots, keep one
frame of each burst.

The NAS never hears about it. Synology Photos backs up what's on the phone and keeps it, so
every photo you deleted in Google Photos stays on the NAS, taking up its disks and showing
up in Synology Photos' timeline.

## The same happens with iCloud Photos

Synology says so itself: the NAS copies aren't removed when you delete the originals in
your phone's built-in Photos app. So:

- **Deleting in Apple's Photos app**, with iCloud Photos on, removes the photo from your
  iPhone and from iCloud. The NAS copy stays.
- **Deleting in the Google Photos app** on your iPhone, with backup on, also deletes the
  photo from the iPhone's library, and so from iCloud too when iCloud Photos is on. The NAS copy still
  stays.

Synology Photos' own app can delete a photo from both the NAS and the phone (More ›
Settings › Deletion Settings), but only when you delete it **in that app**. Tidying up in
Google Photos or Apple's Photos app never reaches the NAS.

The Google Photos app is a good place to tidy up: one delete there clears Google Photos,
your iPhone and iCloud, and PhotoRecull repeats it on the NAS. If you tidy up in Apple's
Photos app instead, Google Photos keeps those photos, and PhotoRecull, which compares with
Google Photos, keeps their NAS copies too, unless you give the command-line version
iCloud Photos' folder to compare with instead
([how](../USAGE.md#library-folder-instead-of-google-photos)).

## Why it's hard to clean up by hand

The NAS copy keeps its name (`IMG_4821.HEIC`), so for a single photo you can find it. But
there's no list of what you deleted in Google Photos: you'd have to compare every month,
photo by photo, against what's left there. Bursts and Live Photos make it worse: a burst
is a dozen files with nearly the same time, and a Live Photo's video has to go with its
photo.

## Doing it safely with PhotoRecull

[PhotoRecull](../) repeats your Google Photos culls on the NAS:

1. You select the photos you kept in Google's Photos Picker, a month at a time.
2. It reads the capture time of each iPhone photo in the NAS folder. File Explorer only has
   to be able to open it, as a network folder or a mapped drive.
3. Copies with no match among the photos you picked are shown in a timeline, dimmed,
   before anything happens. A photo you forgot to select looks deleted too, so press
   **Keep** on anything you still want.
4. **Stage** moves them to a review folder on the NAS, so you can check them and move any
   back. For a backup in your personal space (`\\nas\home\Photos\…`) the folder goes next
   to `Photos`, where Synology Photos doesn't show it; for the Shared Space, you choose it.

Deleting over the network skips the Windows Recycle Bin, so turn on the NAS's own recycle
bin for the shared folder first: [deleting from a NAS](../nas-recycle-bin.md).

[See how it works →](../#how-it-works)
