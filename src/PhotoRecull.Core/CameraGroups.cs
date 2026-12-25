using System.Text.RegularExpressions;

namespace PhotoRecull.Core;

/// <summary>What took a photo, as far as its metadata or file name says.</summary>
public enum CameraGroup
{
    /// <summary>No camera details: a screenshot, an edited export, a scan.</summary>
    Unknown,
    Iphone,
    Android,
    /// <summary>A camera that isn't a phone, or an Apple device that isn't an iPhone.</summary>
    OtherCamera,
}

/// <summary>Which cameras' photos a cleanup considers; the others are left alone.</summary>
public enum PhotoFilter
{
    /// <summary>iPhone photos only: they save the time zone, so they match Google Photos exactly.</summary>
    IphoneOnly,
    /// <summary>iPhone and Android phones' photos.</summary>
    Phones,
    /// <summary>Every photo with a capture time, from any camera.</summary>
    All,
    /// <summary>Android phones' photos only.</summary>
    AndroidOnly,
}

/// <summary>Whether a cleanup considers photos, videos or both; the others are left alone.</summary>
/// <remarks>A Live Photo is a photo, and its video goes with it.</remarks>
public enum MediaFilter
{
    PhotosAndVideos,
    Photos,
    Videos,
}

public static partial class CameraGroups
{
    // Phone makers as they write EXIF's Make, lower case. Sony and Asus make cameras or
    // laptops too, so they count only with a phone model (below).
    private static readonly HashSet<string> AndroidMakes = new(StringComparer.OrdinalIgnoreCase)
    {
        "google", "samsung", "xiaomi", "redmi", "poco", "oneplus", "oppo", "vivo", "realme", "huawei", "honor",
        "motorola", "motorola mobility", "lenovo", "nokia", "hmd global", "fairphone", "nothing", "zte", "nubia",
        "tecno", "infinix", "itel", "meizu", "lge", "lg electronics", "htc", "blackview", "doogee", "ulefone", "cmf",
    };

    /// <summary>The group a photo's make and model put it in; without them, its file name may still tell.</summary>
    public static CameraGroup Of(string? make, string? model, string fileName)
    {
        make = make?.Trim();
        model = model?.Trim();
        if (string.IsNullOrEmpty(make) && string.IsNullOrEmpty(model))
            return AndroidFileName().IsMatch(fileName) ? CameraGroup.Android : CameraGroup.Unknown;
        if (string.Equals(make, "Apple", StringComparison.OrdinalIgnoreCase))
            return (model ?? "").Contains("iPhone", StringComparison.OrdinalIgnoreCase) ? CameraGroup.Iphone : CameraGroup.OtherCamera;
        if (make is not null && AndroidMakes.Contains(make))
            return CameraGroup.Android;
        // Sony's Xperia phones (model "XQ-…", "SO-…" or "Xperia …"), Asus's Zenfone and ROG Phone.
        if ((string.Equals(make, "Sony", StringComparison.OrdinalIgnoreCase) && SonyPhoneModel().IsMatch(model ?? ""))
            || (string.Equals(make, "asus", StringComparison.OrdinalIgnoreCase) && AsusPhoneModel().IsMatch(model ?? "")))
            return CameraGroup.Android;
        return CameraGroup.OtherCamera;
    }

    public static bool Includes(this PhotoFilter filter, PhotoFile photo) => filter switch
    {
        PhotoFilter.IphoneOnly => photo.Group == CameraGroup.Iphone,
        PhotoFilter.AndroidOnly => photo.Group == CameraGroup.Android,
        PhotoFilter.Phones => photo.Group is CameraGroup.Iphone or CameraGroup.Android,
        _ => true,
    };

    public static bool Includes(this MediaFilter filter, PhotoFile photo) =>
        filter == MediaFilter.PhotosAndVideos || PhotoScanner.IsVideo(photo.Path) == (filter == MediaFilter.Videos);

    // Names Android camera apps give: PXL_20260411_103333208.jpg (Pixel),
    // IMG_20260411_103333.jpg and VID_… (most others), 20260411_103333.jpg (Samsung).
    [GeneratedRegex(@"^(PXL_\d{8}_\d{6,9}|(IMG|VID)_\d{8}_\d{6}|\d{8}_\d{6})(\D.*)?\.\w+$", RegexOptions.IgnoreCase)]
    private static partial Regex AndroidFileName();

    [GeneratedRegex(@"^(XQ-|SO-|SOG|Xperia)", RegexOptions.IgnoreCase)]
    private static partial Regex SonyPhoneModel();

    [GeneratedRegex(@"(Zenfone|ROG Phone|ASUS_[A-Z0-9]+D)", RegexOptions.IgnoreCase)]
    private static partial Regex AsusPhoneModel();
}
