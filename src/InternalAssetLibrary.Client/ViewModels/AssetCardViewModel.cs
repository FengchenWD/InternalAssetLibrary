using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using InternalAssetLibrary.Client.Core.LocalAssets;
using InternalAssetLibrary.Client.Services;

namespace InternalAssetLibrary.Client.ViewModels;

public sealed class AssetCardViewModel : INotifyPropertyChanged, IDisposable
{
    private Bitmap? _thumbnail;
    private TimeSpan? _duration;
    private bool _isBatchSelected;
    private bool _isDetailSelected;
    private bool _isBatchMode;
    private double _cardWidth = 218;
    private bool _disposed;

    private AssetCardViewModel(
        Guid id,
        string name,
        string extension,
        LocalMediaType mediaType,
        string sizeLabel,
        string addedLabel,
        LocalAssetAvailability availability,
        string fullPath,
        bool isAvailable,
        IReadOnlyList<string> tags)
    {
        Id = id;
        Name = name;
        Extension = extension;
        MediaType = mediaType;
        SizeLabel = sizeLabel;
        AddedLabel = addedLabel;
        Availability = availability;
        FullPath = fullPath;
        IsAvailable = isAvailable;
        Tags = tags;
        UiLocalization.Register(this, static value => value.RefreshLocalization());
    }

    public Guid Id { get; }

    public string Name { get; }

    public string Extension { get; }

    public LocalMediaType MediaType { get; }

    public string TypeLabel => UiLocalization.Text(MediaType switch
    {
        LocalMediaType.Audio => "音频",
        LocalMediaType.Image => "图片",
        LocalMediaType.Video => "视频",
        _ => "文件"
    });

    public string SizeLabel { get; }

    public string AddedLabel { get; }

    public string DateLabel => AddedLabel[..10];

    public LocalAssetAvailability Availability { get; }

    public string PreviewKey => $"local:{Id:N}";
    public string PreviewRevision { get; private init; } = "";
    public string StatusLabel => UiLocalization.Text(AssetPreviewStatus.Label(PreviewKey, PreviewRevision, Availability switch
    {
        LocalAssetAvailability.Available => "可用",
        LocalAssetAvailability.OfflineStorage => "磁盘离线",
        _ => "暂不可用"
    }));

    public bool IsShortAudio => _duration is { TotalSeconds: <= 15 };
    public bool IsAudio => MediaType == LocalMediaType.Audio;
    public string PrimaryMetric => HasDuration ? DurationLabel : IsTimedMedia ? "--:--" : SizeLabel;
    private string _dimensions = "";
    public bool HasDimensions => _dimensions.Length != 0;
    public void SetDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        _dimensions = $"  ·  {width}×{height}";
        OnPropertyChanged(nameof(Caption));
    }

    public string Caption => Extension + _dimensions + (IsTimedMedia ? "  ·  " + SizeLabel : "") +
        (Tags.Count > 0 ? "  ·  " + TagsLabel : "");
    public string FullInfo => Name + "\n" + FolderPath + "\n" + SizeLabel + " · " + StatusLabel;
    public string Alert => IsAvailable ? AssetPreviewStatus.Label(PreviewKey, PreviewRevision, "") : StatusLabel;
    public bool HasAlert => Alert.Length > 0;
    internal void RefreshPreviewStatus()
    {
        foreach (var name in new[] { nameof(StatusLabel), nameof(Alert), nameof(HasAlert), nameof(FullInfo) })
            OnPropertyChanged(name);
    }

    public int NameSpan => IsAudio ? 1 : 2;
    public double WaveDuration => _duration?.TotalSeconds ?? 0;

    public string FolderPath { get; private init; } = "";

    public string FullPath { get; }

    public bool IsAvailable { get; }

    public IReadOnlyList<string> Tags { get; }

    public Bitmap? Thumbnail => _thumbnail;

    internal string? ThumbnailCachePath { get; private set; }

    public bool HasThumbnail => _thumbnail is not null;

    public bool ShowPlaceholder => _thumbnail is null;

    public bool IsTimedMedia => MediaType is LocalMediaType.Audio or LocalMediaType.Video;

    public Stretch ListThumbnailStretch => MediaType == LocalMediaType.Audio
        ? Stretch.Fill
        : Stretch.UniformToFill;

    public string DurationLabel => FormatDuration(_duration);

    public bool HasDuration => _duration is not null;

    public bool IsBatchSelected
    {
        get => _isBatchSelected;
        set
        {
            if (_isBatchSelected == value)
            {
                return;
            }

            _isBatchSelected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsHighlighted));
        }
    }

    public bool IsDetailSelected
    {
        get => _isDetailSelected;
        set
        {
            if (_isDetailSelected == value)
            {
                return;
            }

            _isDetailSelected = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsHighlighted));
        }
    }

    public bool IsBatchMode
    {
        get => _isBatchMode;
        set
        {
            if (_isBatchMode == value)
            {
                return;
            }

            _isBatchMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsHighlighted));
        }
    }

    public bool IsHighlighted => IsBatchMode ? IsBatchSelected : IsDetailSelected;

    public double CardWidth
    {
        get => _cardWidth;
        set
        {
            if (Math.Abs(_cardWidth - value) < 0.1)
            {
                return;
            }

            _cardWidth = value;
            OnPropertyChanged();
        }
    }

    public string Initial => string.IsNullOrWhiteSpace(Name)
        ? "?"
        : Name[..1].ToUpperInvariant();

    public string CardSecondaryLabel => DateLabel + (Tags.Count > 0 ? " · " + TagsLabel : "");

    public string TagsLabel => Tags.Count == 0
        ? UiLocalization.Text("未添加标签")
        : string.Join("  ·  ", Tags);

    public void SetThumbnail(Bitmap? thumbnail, string? cachePath = null)
    {
        if (_disposed)
        {
            thumbnail?.Dispose();
            return;
        }

        var previous = _thumbnail;
        _thumbnail = thumbnail;
        ThumbnailCachePath = cachePath;
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(HasThumbnail));
        OnPropertyChanged(nameof(ShowPlaceholder));
        DeferredUiResourceDisposer.Dispose(previous);
    }

    public void SetDuration(TimeSpan? duration)
    {
        TimeSpan? normalized = duration is { } value && value >= TimeSpan.Zero ? value : null;
        if (_duration == normalized)
        {
            return;
        }

        _duration = normalized;
        OnPropertyChanged(nameof(WaveDuration));
        OnPropertyChanged(nameof(DurationLabel));
        OnPropertyChanged(nameof(HasDuration));
        OnPropertyChanged(nameof(PrimaryMetric));
    }

    public static AssetCardViewModel FromLocalAsset(LocalAsset asset, string? indexedRootName = null) => new(
        asset.Id,
        Path.GetFileNameWithoutExtension(asset.FileName),
        asset.Extension.TrimStart('.').ToUpperInvariant(),
        asset.MediaType,
        FormatSize(asset.SizeBytes),
        asset.AddedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
        asset.Availability,
        asset.FullPath,
        asset.IsAvailable,
        asset.Tags)
    {
        PreviewRevision = AssetPreviewStatus.Revision(asset),
        FolderPath = string.Join(" / ", new[] { indexedRootName, Path.GetDirectoryName(asset.RelativePath)?.Replace('\\', '/') }
            .Where(value => !string.IsNullOrWhiteSpace(value))) is { Length: > 0 } path
            ? path
            : Path.GetDirectoryName(asset.FullPath) ?? ""
    };

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return $"{value:0.#} {units[index]}";
    }

    private static string FormatDuration(TimeSpan? duration)
    {
        if (duration is not { } value)
        {
            return "--:--";
        }

        var rounded = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(value.TotalSeconds)));
        return rounded.TotalHours >= 1
            ? $"{(int)rounded.TotalHours:00}:{rounded.Minutes:00}:{rounded.Seconds:00}"
            : $"{rounded.Minutes:00}:{rounded.Seconds:00}";
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void RefreshLocalization()
    {
        OnPropertyChanged(nameof(TypeLabel));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(TagsLabel));
        OnPropertyChanged(nameof(CardSecondaryLabel));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var thumbnail = _thumbnail;
        _thumbnail = null;
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(HasThumbnail));
        OnPropertyChanged(nameof(ShowPlaceholder));
        DeferredUiResourceDisposer.Dispose(thumbnail);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
