using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using ZenDroid.Services;

namespace ZenDroid.Models;

public sealed class ChromeTabItem
{
    public ChromeTabItem(ChromeTab tab)
    {
        Tab = tab;
        Title = string.IsNullOrWhiteSpace(tab.Title) ? tab.Url : tab.Title;
        if (Uri.TryCreate(tab.FaviconUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            try { Favicon = new BitmapImage(uri); }
            catch (Exception) { }
        }
    }

    public ChromeTab Tab { get; }
    public string Title { get; }
    public string Url => Tab.Url;
    public bool IsActive => Tab.IsActive == true;
    public Visibility ActiveVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;
    public string ActiveLabel => IsActive ? "Focused" : string.Empty;
    public string AccessibilityName => IsActive ? $"{Title}, focused" : Title;
    public string Initial => string.IsNullOrEmpty(Title) ? "?" : char.ToUpperInvariant(Title[0]).ToString();
    public ImageSource? Favicon { get; }
}