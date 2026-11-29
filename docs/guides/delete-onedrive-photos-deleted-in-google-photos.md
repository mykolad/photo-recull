---
title: Delete photos from OneDrive that you deleted in Google Photos
description: Your iPhone backs up to Google Photos and OneDrive. Deleting a photo in Google Photos leaves its OneDrive copy behind. Here's how to remove those copies.
---

# Delete photos from OneDrive that you deleted in Google Photos

If your iPhone backs up to Google Photos **and** to OneDrive, tidying up in Google Photos
only tidies up Google Photos. Every photo you delete there keeps its copy in OneDrive's
Camera Roll, so OneDrive slowly fills with the photos you already decided not to keep:
blurry shots, duplicates, the other frames of every burst.

Nothing tells OneDrive what you deleted. The copies stay until you delete them yourself.

## Why you can't just search for them

OneDrive renames each photo after the moment it was taken, in UTC, to the millisecond.
The photo Google Photos calls `IMG_4821.HEIC` is `20261025_092323544_iOS.heic` in OneDrive,
so there's no name to search for ([why OneDrive renames them](onedrive-iphone-photo-file-names.md)).

## The manual way

1. In Google Photos, note what you deleted: there's no list of it, so you go by what's
   missing from each day.
2. In File Explorer, open OneDrive's Camera Roll and sort by date taken.
3. For each day, compare the photos with what's left in Google Photos, and delete the
   copies of the ones that are gone. A burst is a dozen near-identical files, and a Live
   Photo is a photo and a video that both have to go.

It works for a handful of photos. For hundreds a month, it's hours of squinting at
thumbnails, and one wrong delete removes a photo you meant to keep.

## The quick way: PhotoRecull

[PhotoRecull](../) does the comparison for you:

1. You select the photos you **kept**, in Google's own Photos Picker, a month at a time.
2. It reads the capture time of every iPhone photo in OneDrive's Camera Roll.
3. Copies with no match among the photos you picked are marked to remove, dimmed in a
   timeline with bursts stacked, before anything happens. Check them: a photo you forgot
   to select looks deleted too, so press **Keep** on anything you still want.
4. You stage them to a review folder, where you can still move any back, or delete them.
   In the Windows app, deleting from your PC uses the Recycle Bin; Windows asks before
   deleting a file it can't recycle, and the command-line version's delete is permanent.

It runs on your PC, reads only capture times from Google Photos, and has a free trial:
scan and review as much as you like, and clean up your first month.

[See how it works →](../#how-it-works)
