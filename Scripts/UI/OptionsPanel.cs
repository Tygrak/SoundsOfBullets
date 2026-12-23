using System;
using System.Collections.Generic;
using Godot;
using SoundOfBullets.Core;

namespace SoundOfBullets.UI;

/// <summary>
/// Options widget: master/music/FX sliders and a rebindable key for every action.
///
/// The layout (title, three sliders, one button per action) lives in
/// <c>Scenes/OptionsPanel.tscn</c>; this script finds those nodes by name, keeps
/// them in sync with <see cref="GameSettings"/> and handles the "press a key"
/// capture.
/// </summary>
public partial class OptionsPanel : Control
{
    private HSlider _master = null!;
    private HSlider _music = null!;
    private HSlider _sfx = null!;
    private Label _masterValue = null!;
    private Label _musicValue = null!;
    private Label _sfxValue = null!;
    private Label? _hint;
    private CheckButton? _bossBlob;
    private CheckButton? _backgroundParticles;

    private readonly Dictionary<string, Button> _bindButtons = new(StringComparer.OrdinalIgnoreCase);

    private string? _awaiting;
    private bool _connecting;

    public override void _Ready()
    {
        GameSettings.EnsureLoaded();

        _master = GetNode<HSlider>("MasterSlider");
        _music = GetNode<HSlider>("MusicSlider");
        _sfx = GetNode<HSlider>("SfxSlider");
        _masterValue = GetNode<Label>("MasterValue");
        _musicValue = GetNode<Label>("MusicValue");
        _sfxValue = GetNode<Label>("SfxValue");
        _hint = GetNodeOrNull<Label>("Hint");
        _bossBlob = GetNodeOrNull<CheckButton>("BossBlobToggle");
        _backgroundParticles = GetNodeOrNull<CheckButton>("BackgroundParticlesToggle");

        if (_bossBlob != null)
        {
            _bossBlob.ButtonPressed = GameSettings.BossPositionBlob;
            _bossBlob.Toggled += OnBossBlobToggled;
        }

        if (_backgroundParticles != null)
        {
            _backgroundParticles.ButtonPressed = GameSettings.BackgroundParticles;
            _backgroundParticles.Toggled += OnBackgroundParticlesToggled;
        }

        foreach ((string action, _) in GameSettings.Bindings)
        {
            string node = "Keys/" + action;

            if (HasNode(node))
            {
                Button button = GetNode<Button>(node);
                button.Pressed += () => BeginCapture(action);
                _bindButtons[action] = button;
            }
        }

        _master.DragEnded += _ => SaveVolumes();
        _music.DragEnded += _ => SaveVolumes();
        _sfx.DragEnded += _ => SaveVolumes();

        _master.ValueChanged += value => OnVolumeIfReady(VolumeChannel.Master, value);
        _music.ValueChanged += value => OnVolumeIfReady(VolumeChannel.Music, value);
        _sfx.ValueChanged += value => OnVolumeIfReady(VolumeChannel.Sfx, value);

        GameSettings.Changed += Refresh;
        Refresh();
    }

    public override void _ExitTree()
    {
        GameSettings.Changed -= Refresh;
        SaveVolumes();
    }

    private void SaveVolumes() => GameSettings.Save();

    private void OnVolume(VolumeChannel channel, double value)
    {
        GameSettings.SetVolume(channel, (float)value);
        Refresh();
    }

    private void OnVolumeIfReady(VolumeChannel channel, double value)
    {
        if (!_connecting)
        {
            OnVolume(channel, value);
        }
    }

    private void OnBossBlobToggled(bool enabled)
    {
        if (!_connecting)
        {
            GameSettings.SetBossPositionBlob(enabled);
        }
    }

    private void OnBackgroundParticlesToggled(bool enabled)
    {
        if (!_connecting)
        {
            GameSettings.SetBackgroundParticles(enabled);
        }
    }

    private void BeginCapture(string action)
    {
        _awaiting = action;

        if (_hint != null)
        {
            _hint.Text = "press a key for " + ActionName(action) + "   (ESC cancels)";
        }

        Refresh();
    }

    private void EndCapture(bool applied)
    {
        _awaiting = null;

        if (_hint != null)
        {
            _hint.Text = applied ? "binding saved" : "binding cancelled";
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (_awaiting == null || @event is not InputEventKey key || !key.Pressed || key.Echo)
        {
            return;
        }

        GetViewport().SetInputAsHandled();

        if (key.Keycode == Key.Escape)
        {
            EndCapture(applied: false);
            return;
        }

        GameSettings.SetBinding(_awaiting, key.Keycode);
        EndCapture(applied: true);
        Refresh();
    }

    private void Refresh()
    {
        if (_master == null)
        {
            return;
        }

        _connecting = true;
        _master.Value = GameSettings.MasterVolume;
        _music.Value = GameSettings.MusicVolume;
        _sfx.Value = GameSettings.SfxVolume;

        if (_bossBlob != null)
        {
            _bossBlob.ButtonPressed = GameSettings.BossPositionBlob;
        }

        if (_backgroundParticles != null)
        {
            _backgroundParticles.ButtonPressed = GameSettings.BackgroundParticles;
        }

        _connecting = false;

        _masterValue.Text = Percent(GameSettings.MasterVolume);
        _musicValue.Text = Percent(GameSettings.MusicVolume);
        _sfxValue.Text = Percent(GameSettings.SfxVolume);

        foreach ((string action, Key _) in GameSettings.Bindings)
        {
            if (!_bindButtons.TryGetValue(action, out Button? button))
            {
                continue;
            }

            if (_awaiting == action)
            {
                button.Text = "press a key...";
                button.AddThemeColorOverride("font_color", new Color(1f, 0.85f, 0.4f));
            }
            else
            {
                button.Text = GameSettings.KeyName(GameSettings.GetBinding(action));
                button.RemoveThemeColorOverride("font_color");
            }
        }
    }

    private static string Percent(float value) => $"{Mathf.RoundToInt(value * 100f)}%";

    /// <summary>Pretty label for an action id (<c>move_left</c> -&gt; "Move left").</summary>
    public static string ActionName(string action)
    {
        string text = action.Replace('_', ' ');
        return text.Length == 0 ? action : char.ToUpperInvariant(text[0]) + text[1..];
    }
}
