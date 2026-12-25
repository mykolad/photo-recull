---
title: PhotoRecull
description: Deleted it from Google Photos? PhotoRecull removes it from OneDrive, your NAS and your other backups too.
---

<div class="hero">
  <div class="hero-text">
    <h1>Deleted it from Google Photos? Now it's gone from your other backups too.</h1>
    <p class="lede">
      Your iPhone backs up to Google Photos <strong>and</strong> to OneDrive, a NAS or another
      folder. You tidy up in Google Photos, but every photo you deleted there stays in your
      other copies. PhotoRecull finds them and clears them out, so your backups match the
      library you actually kept.
    </p>
    <p class="actions">
      <span class="button button-primary">Coming soon to the Microsoft Store</span>
      <a class="button" href="#how-it-works">How it works</a>
    </p>
    <p class="hero-note">Windows 10 and 11 · Free trial · €9.99 once</p>
  </div>
  <figure class="hero-media">
    <video src="assets/screenshots/cleanup-flow.mp4" poster="assets/screenshots/cleanup-flow-poster.jpg" width="1600" height="1068" controls autoplay loop muted playsinline aria-label="A cleanup from start to finish: pick, check the range, scan, review, stage, a last look at the staged photos, and History"></video>
    <figcaption>A month's cleanup, start to finish, on a demo library.</figcaption>
  </figure>
</div>

## Why not just do it by hand?

Because the same photo has a different name in every backup. Your iPhone and Google Photos
call it one thing; OneDrive renames it after the moment it was taken, in UTC, to the
millisecond; Synology Photos keeps the name but files it in a folder per month:

<div class="same-photo">
  <div><span>iPhone and Google Photos</span><code>IMG_4821.HEIC</code></div>
  <div><span>OneDrive</span><code>20261025_092323544_iOS.heic</code></div>
  <div><span>Synology Photos</span><code>2026\10\IMG_4821.HEIC</code></div>
</div>

So there's nothing to search for. Finding the copies of the photos you deleted means
comparing capture times, photo by photo, across hundreds of photos a month. A burst is a
dozen near-identical files, and a Live Photo is a photo and a video that must go together.
PhotoRecull reads each photo's capture time and matches it to Google Photos for you.

## Why PhotoRecull

<div class="features">
  <div>
    <h3>Your Google Photos cull, repeated</h3>
    <p>You pick the photos you kept in Google's own Photos Picker. Any copy in your other
    backups with no match is one you deleted, so it's marked to go.</p>
  </div>
  <div>
    <h3>You review everything first</h3>
    <p>A timeline shows every photo, newest first, with the ones to remove dimmed. Spot one
    you forgot to pick? Press <strong>Keep</strong>.</p>
  </div>
  <div>
    <h3>Safe by default</h3>
    <p>Stage first: candidates move to a review folder and nothing is deleted. Changed your
    mind? Move them back. Delete only when you're sure.</p>
  </div>
  <div>
    <h3>Bursts and Live Photos understood</h3>
    <p>A burst is one stack: keep your favourite frame and the rest go. A Live Photo's video
    always goes with its photo.</p>
  </div>
  <div>
    <h3>Any backup folder</h3>
    <p>OneDrive's Camera Roll, Synology Photos or another NAS, or any folder File Explorer
    can open, whichever app backs up to it. Add every one and clean them in one go.</p>
  </div>
  <div>
    <h3>Private by design</h3>
    <p>PhotoRecull runs on your PC. It uses only the capture time of the photos you pick,
    never downloads them, and has no servers or analytics.</p>
  </div>
</div>

<figure class="screenshot">
  <img src="assets/screenshots/burst.jpg" alt="An expanded burst: one frame stays, three go" width="1012" height="270" loading="lazy">
  <figcaption>Bursts open up so you can see which frame you kept.</figcaption>
</figure>

## How it works

<ol class="steps">
  <li><strong>Pick.</strong> Choose a month and select the photos you still have in Google's
  Photos Picker, in your browser.</li>
  <li><strong>Scan.</strong> PhotoRecull reads the capture time of each iPhone photo in your
  backup folders: OneDrive, a NAS, or any other.</li>
  <li><strong>Review.</strong> Photos with no match were deleted from Google Photos. Check them
  in the timeline and keep anything you want.</li>
  <li><strong>Clean up.</strong> Stage them to a review folder, or delete them.</li>
</ol>

<figure class="screenshot">
  <img src="assets/screenshots/review.jpg" alt="PhotoRecull's review timeline: photos deleted from Google Photos are dimmed and marked to remove, bursts are stacked" width="1600" height="994" loading="lazy">
  <figcaption>Every photo you deleted from Google Photos, dimmed and marked to remove, before anything happens.</figcaption>
</figure>

## What it works with

<div class="works-with">
  <div>
    <h3>The photos you kept</h3>
    <p class="works-with-note">What PhotoRecull compares your backups with.</p>
    <ul>
      <li><strong>Google Photos</strong>, by selecting the photos you kept in Google's own
      Photos Picker, a month or any range at a time.</li>
      <li><strong>A Google Takeout export</strong> of Google Photos: your whole library at
      once, nothing to select.</li>
    </ul>
    <ul>
      <li><strong>A library folder</strong>, such as the one iCloud for Windows keeps in sync
      with iCloud Photos: everything in it counts as kept. In the command-line version.</li>
    </ul>
    <p class="planned">Planned: a library folder in the Windows app.</p>
  </div>
  <div>
    <h3>The backups it cleans up</h3>
    <p class="works-with-note">Where the copies of the photos you deleted are removed.</p>
    <ul>
      <li><strong>OneDrive's Camera Roll</strong>, synced to your PC.</li>
      <li><strong>Synology Photos</strong> or another NAS (QNAP, any other), as a network
      folder or a mapped drive.</li>
      <li><strong>Any folder</strong> File Explorer can open: an external drive, or the
      folder another backup app fills.</li>
    </ul>
    <p class="planned">Planned: OneDrive online, without syncing it to your PC.</p>
  </div>
</div>

iPhone and Android photos by default; Review can show only one of them, or photos from every
camera. PhotoRecull runs on Windows 10 and 11.

## Pricing

<div class="pricing">
  <div>
    <h3>Free trial</h3>
    <p class="price">Free</p>
    <p>Pick, scan and review any month, as often as you like, and stage and delete your
    first cleanup. See exactly what PhotoRecull finds before you pay anything.</p>
  </div>
  <div>
    <h3>PhotoRecull</h3>
    <p class="price">€9.99 <span>once</span></p>
    <p>Stage and delete in every cleanup, every month after. One purchase in the Microsoft
    Store, for every PC you sign in to with your Microsoft account. No subscription.</p>
  </div>
</div>

**Why pay for it?** Every photo you deleted from Google Photos is still taking up space in
your other backups, and that space costs money: a bigger OneDrive plan every month, or
disks in your NAS. Years of photos you deleted add up to gigabytes in every backup, so a
one-time €9.99 can pay for itself in the storage it gives back.

**Why is an open-source app paid?** Buying the Store app is how you support PhotoRecull's
development. The code stays open source under the MIT License, and the command-line
version stays free. The Store app is the one that's ready to use: Google sign-in built in,
nothing to set up, and updates through the Store.

## Questions

**Do I have to select every photo I kept, by hand?**
Not if you use a [Google Takeout](https://takeout.google.com) export: it holds your whole
library, so there's nothing to select, and you can clean up years at once. Otherwise you
select them in Google's own Photos Picker: since 2025 Google no longer lets apps read your
library, so you show PhotoRecull what you kept. Working one month at a time keeps each pick
short, PhotoRecull remembers every pick, and the review catches anything you forgot to
select: press **Keep** on it.

**Does PhotoRecull change anything in Google Photos?**
No. It only has read access to the photos you select in the Photos Picker, and of those it
uses only the capture time.
See the [privacy policy](privacy.md).

**What do I need?**
Windows 10 or 11, and iPhone photos backed up to Google Photos and to at least one other
folder: OneDrive, a NAS such as Synology, or any folder File Explorer can open.

**Can I undo it?**
Yes, if you stage first: photos move to a review folder and nothing is deleted, so you can
move any back. In the Windows app, deleting from your PC sends photos to the Recycle Bin;
if Windows can't recycle a file, it asks before deleting it for good. The command-line
version's `--delete` is always permanent. Deleting from a NAS skips the Windows Recycle
Bin, so turn on the NAS's own recycle bin first:
[how to, and what PhotoRecull checks](nas-recycle-bin.md).

**I use iCloud Photos too. Does deleting there clean up OneDrive or my NAS?**
No: OneDrive's camera upload and Synology Photos' backup never remove a copy when you delete
the photo elsewhere. Deleting in the Google Photos app on your iPhone, with backup on, removes
it from Google Photos, the iPhone and iCloud, so tidy up there and PhotoRecull repeats it on OneDrive and
your NAS. Photos you delete only in Apple's Photos app are still in Google Photos, so their
copies stay; the command-line version can compare with iCloud Photos' folder instead
([how](USAGE.md#library-folder-instead-of-google-photos)).

**What about photos from other phones or cameras?**
By default PhotoRecull shows and removes photos from iPhones and Android phones. In Review
you can choose only one of them, or everything; photos from cameras not chosen are left
alone. The same goes for photos and videos: Review can show and remove only one of them.
An iPhone saves the time zone with its photos, so they match Google Photos exactly. A
photo saved without its time zone (some Android phones and cameras, older iPhones) stays whenever one of the photos you kept could be it, in any time zone, so a burst from
such a camera stays whole when you kept one frame. It's only removed when none of the
photos you kept could be it.

**Is it open source?**
Yes, under the MIT License, and the command-line version is free. Buying the Store app
supports its development; see [Pricing](#pricing) and [Open source](developers.md).

## Guides

- [Delete photos from OneDrive that you deleted in Google Photos](guides/delete-onedrive-photos-deleted-in-google-photos.md)
- [Synology Photos keeps the photos you deleted from Google Photos](guides/synology-photos-keeps-deleted-photos.md)
- [Why OneDrive renames your iPhone photos](guides/onedrive-iphone-photo-file-names.md)
- [Google Photos API change (2025): why apps can't read your library](guides/google-photos-api-change-2025.md)
- [Deleting from a NAS: turn on its recycle bin first](nas-recycle-bin.md)
