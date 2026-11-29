---
title: Why OneDrive renames your iPhone photos
description: OneDrive's Camera Upload names iPhone photos like 20261025_092323544_iOS.heic. What the name means, and why it makes finding a photo's copy hard.
---

# Why OneDrive renames your iPhone photos

Your iPhone calls a photo `IMG_4821.HEIC`. After OneDrive's camera upload, the same photo in
OneDrive's Camera Roll is called something like:

```
20261025_092323544_iOS.heic
```

## What the name means

| Part | Meaning |
|---|---|
| `20261025` | The date it was taken: 25 October 2026 |
| `092323544` | The time it was taken, to the millisecond: 09:23:23.544 |
| `iOS` | It came from an iPhone or iPad |

The time is in **UTC**, not your local time, so a photo taken at 11:23 in Central Europe
in summer is named `0923…`. Names are unique and sort in the order the photos were taken,
whatever the iPhone's own numbering did.

OneDrive can also sort new uploads into folders by year and month
(`Camera Roll\2026\10\…`), but the file names stay the same.

## Why it matters

The name no longer says which photo it is in Google Photos, iCloud or on your phone, where
it's still `IMG_4821.HEIC`. To find OneDrive's copy of a photo, you have to go by when it
was taken, to the second, and convert between your time zone and UTC.

That's what [PhotoRecull](../) does: it matches OneDrive's copies to the photos you kept in
Google Photos by capture time, and shows you the copies of the ones you deleted to review. See
[deleting OneDrive photos you deleted in Google Photos](delete-onedrive-photos-deleted-in-google-photos.md).
