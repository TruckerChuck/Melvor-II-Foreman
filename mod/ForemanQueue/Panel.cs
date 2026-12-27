using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace ForemanQueue;

/// <summary>
/// The queue in the game: a small box you can drag and fold, with the steps, what it is doing, and Start, Pause, Skip and Clear. Hidden while
/// there's no queue.
/// </summary>
internal sealed class Panel
{
    private static readonly Color Gold = new(0.95f, 0.75f, 0.30f), Soft = new(0.78f, 0.72f, 0.66f), Good = new(0.55f, 0.80f, 0.45f), Bad = new(0.90f, 0.55f, 0.35f);
    private const string ThemePath = "res://Assets/Styles/Themes/default.tres";

    private readonly Runner _queue;
    private readonly CanvasLayer _layer = new() { Layer = 90, Name = "ForemanQueue" };
    private readonly PanelContainer _box = new();
    private readonly Label _title = Text(16, Gold), _now = Text(14, null), _note = Text(13, Soft);
    private readonly ProgressBar _bar = new() { MinValue = 0, MaxValue = 1, Step = 0.001, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 6) };
    private readonly VBoxContainer _steps = new(), _body = new();
    private readonly ScrollContainer _scroll = new() { CustomMinimumSize = new Vector2(0, 40), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
    private readonly Button _go, _skip, _clear, _fold;
    private readonly string _file;
    private readonly Place _place;
    private bool _placed;
    private Label? _follow;
    private int _drawn = -1;
    private ulong _at;
    private Vector2? _grabbed;

    /// <param name="file">Where it keeps the place it was put.</param>
    public Panel(Runner queue, Window root, string file)
    {
        (_queue, _file) = (queue, file);
        _place = Link.Read(file, Json.Default.Place) is { } p && float.IsFinite(p.X) && float.IsFinite(p.Y) ? p : new Place();
        if (ResourceLoader.Exists(ThemePath) && ResourceLoader.Load<Theme>(ThemePath) is { } theme) _box.Theme = theme;
        var look = new StyleBoxFlat { BgColor = new Color(0.10f, 0.07f, 0.06f, 0.96f), BorderColor = new Color(0.45f, 0.33f, 0.18f) };
        look.SetBorderWidthAll(2);
        look.SetCornerRadiusAll(6);
        look.SetContentMarginAll(10);
        _box.AddThemeStyleboxOverride("panel", look);
        _box.CustomMinimumSize = new Vector2(330, 0);

        _fold = Press("–", () => { _place.Folded = !_place.Folded; _drawn = -1; Keep(); });
        _go = Press("Start", () => { if (_queue.Status().State == "running") _queue.Pause(); else _queue.Go(); });
        _skip = Press("Skip", _queue.Skip);
        _clear = Press("Clear", _queue.Clear);

        var head = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        _title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(_title);
        // Not among the buttons below: folded away, it was gone just when you want it.
        head.AddChild(_go);
        head.AddChild(_fold);
        var buttons = new HBoxContainer();
        foreach (var b in new[] { _skip, _clear }) buttons.AddChild(b);
        _steps.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        _scroll.AddChild(_steps);
        foreach (Control c in new Control[] { _scroll, buttons }) _body.AddChild(c);
        var all = new VBoxContainer();
        foreach (Control c in new Control[] { head, _now, _bar, _note, _body }) all.AddChild(c);
        _box.AddChild(all);
        _box.GuiInput += Drag;
        _layer.AddChild(_box);
        root.AddChild(_layer);
    }

    /// <summary>Called every frame: draws only when something changed, and four times a second while a step is running.</summary>
    public void Refresh(bool playing)
    {
        bool show = playing && _queue.Current is not null;
        if (_layer.Visible != show) { _layer.Visible = show; _drawn = -1; }
        if (!show) return;
        // The window can be smaller than when it was put there.
        if (!_placed) (_placed, _box.Position) = (true, InView(new Vector2(_place.X, _place.Y)));
        ulong now = Time.GetTicksMsec();
        bool changed = _drawn != _queue.Version;
        if (!changed && now - _at < 250) return;
        _at = now;
        var s = _queue.Status();
        if (_queue.Current is not { } plan) return;
        var step = plan.Steps.ElementAtOrDefault(s.At);
        _now.Text = step is null ? s.Text : step.Then ? $"Plan done. Now: {step.Name}" : $"{Math.Min(s.At + 1, s.Count)} of {s.Count}: {step.Name}";
        _bar.Value = step is null or { Then: true } ? 1 : s.Share;
        _note.Text = step is null ? "" : s.Text != "" ? s.Text : step.Until ?? "";
        _note.Visible = _note.Text != "";
        if (!changed) { Fit(); return; }
        _drawn = _queue.Version;
        _at = now - 220; // laid out by the next frame or two: then it is fitted
        _title.Text = plan.Title == "" ? "Foreman Queue" : plan.Title;
        _go.Text = s.State == "running" ? "Pause" : "Start";
        _go.Visible = s.State != "done";
        _skip.Disabled = step is null;
        _fold.Text = _place.Folded ? "+" : "–";
        _body.Visible = !_place.Folded;
        foreach (var old in _steps.GetChildren()) old.QueueFree();
        for (int i = 0; i < plan.Steps.Count; i++)
        {
            var x = plan.Steps[i];
            string? why = i < s.Ended.Count ? s.Ended[i] : null;
            var line = Text(13, i == s.At ? Gold : i > s.At ? null : why is null ? Good : Bad);
            line.Text = $"{(i < s.At ? why is null ? "✓" : "!" : i == s.At ? "▶" : "·")} {x.Name}, {why ?? x.Until}";
            _steps.AddChild(line);
            if (i == s.At) _follow = line;
        }
        _box.ResetSize();
    }

    /// <summary>As high as the steps are, up to a point, once they have been laid out; then to the step at hand, once per change.</summary>
    private void Fit()
    {
        float high = Math.Min(260, _steps.GetCombinedMinimumSize().Y);
        if (Math.Abs(_scroll.CustomMinimumSize.Y - high) > 1)
        {
            _scroll.CustomMinimumSize = new Vector2(0, high);
            _box.ResetSize();
            return;
        }
        if (_follow is { } line && GodotObject.IsInstanceValid(line)) _scroll.EnsureControlVisible(line);
        _follow = null;
    }

    private void Drag(InputEvent e)
    {
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } b)
        {
            _grabbed = b.Pressed ? b.Position : null;
            if (!b.Pressed && _box.Position != new Vector2(_place.X, _place.Y)) Keep();
        }
        else if (e is InputEventMouseMotion m && _grabbed is { } from) _box.Position = InView(_box.Position + m.Position - from);
    }

    private Vector2 InView(Vector2 at) => at.Clamp(Vector2.Zero, (_box.GetViewportRect().Size - new Vector2(60, 40)).Max(Vector2.Zero));

    private void Keep()
    {
        (_place.X, _place.Y) = (_box.Position.X, _box.Position.Y);
        Link.Write(_file, _place, Json.Default.Place);
    }

    private static Label Text(int size, Color? color)
    {
        var l = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = Control.MouseFilterEnum.Pass };
        l.AddThemeFontSizeOverride("font_size", size);
        if (color is { } c) l.AddThemeColorOverride("font_color", c);
        return l;
    }

    private static Button Press(string text, Action act)
    {
        var b = new Button { Text = text, FocusMode = Control.FocusModeEnum.None };
        b.AddThemeFontSizeOverride("font_size", 13);
        b.Pressed += act;
        return b;
    }
}
