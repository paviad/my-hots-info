using Microsoft.Maui.Controls.Shapes;
using MyHotsInfo.Utils;

namespace MyHotsInfo.Controls;

/// <summary>
/// The title bar's profile reader light: a grey dot while idle, a flipping orange hourglass while
/// a captured profile page is read, a green dot once it's done. The tooltip says what was read.
/// </summary>
public class ProfileScanIndicator : HorizontalStackLayout {
    private static readonly Color IdleColor = Color.FromArgb("#8A8A8A");
    private static readonly Color ReadingColor = Color.FromArgb("#F5A524");
    private static readonly Color DoneColor = Color.FromArgb("#30C060");

    private readonly ProfileScanStatus _status;
    private readonly Ellipse _dot;
    private readonly Label _hourglass;

    /// <summary>The BattleTag of the last profile read.</summary>
    private readonly Label _player;
    private bool _flipping;

    public ProfileScanIndicator(ProfileScanStatus status) {
        _status = status;
        Spacing = 5;
        VerticalOptions = LayoutOptions.Center;
        Margin = new Thickness(0, 0, 8, 0);

        _dot = new Ellipse { WidthRequest = 10, HeightRequest = 10, VerticalOptions = LayoutOptions.Center };
        _hourglass = new Label {
            Text = "⌛",
            FontSize = 16,
            TextColor = ReadingColor,
            WidthRequest = 18,
            HorizontalTextAlignment = TextAlignment.Center,
            VerticalTextAlignment = TextAlignment.Center,
            IsVisible = false,
        };
        Children.Add(new Grid { WidthRequest = 18, Children = { _dot, _hourglass } });
        _player = new Label {
            FontSize = 12,
            TextColor = IdleColor,
            VerticalTextAlignment = TextAlignment.Center,
        };
        Children.Add(_player);

        status.Changed += Update;
        Update();
    }

    private void Update() {
        var reading = _status.State == ProfileScanState.Reading;
        _dot.IsVisible = !reading;
        _dot.Fill = _status.State == ProfileScanState.Done ? DoneColor : IdleColor;
        _hourglass.IsVisible = reading;
        _player.Text = reading ? "reading…" : _status.Player ?? "no profile yet";
        ToolTipProperties.SetText(this, _status.Detail);

        if (reading && !_flipping) {
            _ = Flip();
        }
    }

    /// <summary>Turns the hourglass over and over while a page is being read.</summary>
    private async Task Flip() {
        _flipping = true;
        try {
            while (_status.State == ProfileScanState.Reading) {
                await _hourglass.RotateToAsync(180, 400, Easing.CubicInOut);
                _hourglass.Rotation = 0;
                await Task.Delay(250);
            }
        }
        finally {
            _hourglass.Rotation = 0;
            _flipping = false;
        }
    }
}
