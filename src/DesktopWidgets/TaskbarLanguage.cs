using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using static DesktopWidgets.CardParts;

namespace DesktopWidgets;

/// <summary>The dock's input language button, with more than one language only, and the panel it opens.</summary>
internal sealed partial class TaskbarWindow
{
    private readonly TextBlock _languageText = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _languageLook = new() { Interval = TimeSpan.FromMilliseconds(60) }; // the window in front switches a moment after the keys
    private DockLanguage.Layout? _layout;
    private LanguagePanel? _languagePanel;
    private bool _languageOn;
    private int _languageLooks; // left to do: some programs take their time

    private Border LanguageButton() => PlateButton(_languageText, null, ToggleLanguagePanel, 42);

    private void StartLanguage()
    {
        _languageLook.Tick += (_, _) =>
        {
            if (--_languageLooks <= 0)
                _languageLook.Stop();
            UpdateLanguage();
        };
        HwndSource.FromHwnd(_hwnd)!.AddHook((IntPtr _, int msg, IntPtr _, IntPtr input, ref bool _) =>
        {
            if (msg == DockLanguage.KeyMessage && DockLanguage.IsModifierUp(input))
                LookAtLanguage();
            return IntPtr.Zero;
        });
        UpdateLanguage();
    }

    /// <summary>After what may have switched it.</summary>
    private void LookAtLanguage()
    {
        _languageLooks = 12; // Store apps can take half a second
        _languageLook.Start();
    }

    private void StopLanguage()
    {
        _languagePanel?.Close();
        _languageLook.Stop();
        if (_languageOn)
            DockLanguage.WatchKeys(_hwnd, false);
    }

    /// <summary>Shows the language of the window in front. Also called with every tick, for languages added or removed and switched in other ways.</summary>
    private void UpdateLanguage()
    {
        if (_hwnd == IntPtr.Zero)
            return;
        var layouts = DockLanguage.All();
        _languagePanel?.Show(layouts);
        var on = SettingsStore.Current.DockLanguage && layouts.Count > 1;
        if (on != _languageOn)
        {
            _languageOn = on;
            DockLanguage.WatchKeys(_hwnd, on);
            ShowButtons();
        }
        if (!on)
        {
            _languagePanel?.Dismiss();
            return;
        }
        if (_menuOpen || _languagePanel?.IsActive == true)
            return; // in front themselves
        if (DockLanguage.Of(DockLanguage.Target()) is not { } layout || layout == _layout)
            return;
        _layout = layout;
        _languageText.Text = layout.Short;
        _language.ToolTip = layout.KeyboardName is { } keyboard ? $"{layout.Name}\n{keyboard}" : layout.Name;
    }

    private void ToggleLanguagePanel() => CardWindow.OpenOrClose(_languagePanel, () => new LanguagePanel(this, Native.GetForegroundWindow(), DockLanguage.Target()), card => _languagePanel = card);

    /// <summary>The window has to be in front again first: Windows gives it the language of the one before when it gets there.</summary>
    private void UseLanguage(DockLanguage.Layout layout, IntPtr front, IntPtr target) => Dispatcher.InvokeAsync(() =>
    {
        if (front != IntPtr.Zero && Native.GetForegroundWindow() != front)
            Native.SetForegroundWindow(front);
        DockLanguage.Use(layout, target);
        LookAtLanguage();
    }, DispatcherPriority.Background);

    /// <summary>The languages set in Windows, for the window that was in front when it opened.</summary>
    private sealed class LanguagePanel : DockCard
    {
        private const double PanelWidth = 250;
        private readonly IntPtr _front, _target;
        private readonly StackPanel _list = new();
        private List<DockLanguage.Layout> _known = new();

        public LanguagePanel(TaskbarWindow owner, IntPtr front, IntPtr target) : base(owner, owner._language, "Language", new Thickness(14, 12, 14, 12))
        {
            (_front, _target) = (front, target);
            Body = new StackPanel { Width = PanelWidth, Children = { _list, CardLine(), CardLink(this, Strings.LanguageSettings, "ms-settings:regionlanguage") } };
            Show(DockLanguage.All());
        }

        /// <summary>Lists them anew when one was added or removed in Windows.</summary>
        public void Show(List<DockLanguage.Layout> layouts)
        {
            if (layouts.SequenceEqual(_known))
                return;
            _known = layouts;
            _list.Children.Clear();
            var now = DockLanguage.Of(_target) ?? Owning._layout;
            foreach (var layout in layouts)
            {
                var twice = layouts.Count(l => l.Name == layout.Name) > 1;
                _list.Children.Add(CardChoice(twice && layout.KeyboardName is { } keyboard ? $"{layout.Name}, {keyboard}" : layout.Name, layout == now, () =>
                {
                    Dismiss();
                    Owning.UseLanguage(layout, _front, _target);
                }));
            }
        }
    }
}
