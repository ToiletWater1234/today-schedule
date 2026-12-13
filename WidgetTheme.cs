using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace ReviewWidget
{
    sealed class ThemeSettings
    {
        public string Preset { get; set; }
        public Dictionary<string, string> Colors { get; set; }
        public int Opacity { get; set; }
    }

    static class WidgetPalette
    {
        internal sealed class Preset
        {
            public readonly string Name;
            public readonly string[] Colors;

            public Preset(string name, params string[] colors)
            {
                Name = name;
                Colors = colors;
            }
        }

        sealed class ColorSlot : INotifyPropertyChanged
        {
            Color color;
            public Color Color
            {
                get { return color; }
                set
                {
                    if (color == value) return;
                    color = value;
                    var changed = PropertyChanged;
                    if (changed != null) changed(this, new PropertyChangedEventArgs("Color"));
                }
            }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        public const int MinimumOpacity = 35;
        public const string Custom = "自定义";
        public static readonly KeyValuePair<string, string>[] Roles =
        {
            new KeyValuePair<string, string>("Header", "顶部背景"),
            new KeyValuePair<string, string>("HeaderText", "日期与未选标签文字"),
            new KeyValuePair<string, string>("Surface", "窗口底色"),
            new KeyValuePair<string, string>("Accent", "强调色"),
            new KeyValuePair<string, string>("Button", "按钮背景"),
            new KeyValuePair<string, string>("ButtonText", "按钮文字与图标"),
            new KeyValuePair<string, string>("ActiveTab", "选中标签背景"),
            new KeyValuePair<string, string>("TabHover", "标签悬停背景"),
            new KeyValuePair<string, string>("Border", "边框线"),
            new KeyValuePair<string, string>("Hover", "卡片悬停背景"),
            new KeyValuePair<string, string>("Error", "错误提示文字"),
            new KeyValuePair<string, string>("Danger", "删除按钮背景"),
            new KeyValuePair<string, string>("DangerHover", "删除按钮悬停背景")
        };

        public static readonly Preset[] Presets =
        {
            new Preset("经典青绿", "#173F43", "#D1E8E1", "#F1F6F4", "#106450", "#2A5154", "#FFFFFF",
                "#F0E5BC", "#3A6262", "#D8E5E0", "#DFEDE6", "#93381E", "#F5E4DB", "#F0D7CB"),
            new Preset("深海蓝", "#1C3554", "#D5E8FF", "#F0F5FB", "#1C5688", "#2D4B70", "#FFFFFF",
                "#DAE9FC", "#3E638E", "#CFDDEA", "#E2EDF9", "#963F33", "#F7E5E1", "#EFD3CE"),
            new Preset("暮色紫", "#392D50", "#EAE0F8", "#F6F2FA", "#62458B", "#503D67", "#FFFFFF",
                "#EDDEF8", "#6B5683", "#DED5E9", "#EDE5F5", "#923A53", "#F8E4EA", "#F0D2DC"),
            new Preset("暖陶棕", "#4E3028", "#F3DFD1", "#FAF3E9", "#85472D", "#6A463A", "#FFFFFF",
                "#F6DFAF", "#855A47", "#E7DAC9", "#F5E7D7", "#9B3829", "#F7DFD5", "#EDCCBE")
        };

        static readonly Dictionary<string, ColorSlot> slots = Roles.Select((role, index) =>
            new { role.Key, Slot = new ColorSlot { Color = Parse(Presets[0].Colors[index]) } })
            .ToDictionary(entry => entry.Key, entry => entry.Slot, StringComparer.Ordinal);

        public static SolidColorBrush Brush(string role)
        {
            var slot = slots[role];
            var brush = new SolidColorBrush(slot.Color);
            BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding("Color") { Source = slot });
            return brush;
        }

        public static Color Parse(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }

        public static ThemeSettings FromPreset(string name, int opacity)
        {
            var preset = Presets.FirstOrDefault(entry => entry.Name == name) ?? Presets[0];
            return new ThemeSettings
            {
                Preset = preset.Name,
                Colors = Roles.Select((role, index) => new { role.Key, Hex = preset.Colors[index] })
                    .ToDictionary(entry => entry.Key, entry => entry.Hex, StringComparer.Ordinal),
                Opacity = opacity
            };
        }

        public static ThemeSettings Copy(ThemeSettings settings)
        {
            return new ThemeSettings { Preset = settings.Preset, Opacity = settings.Opacity,
                Colors = new Dictionary<string, string>(settings.Colors, StringComparer.Ordinal) };
        }

        public static ThemeSettings Read(string path)
        {
            var defaults = FromPreset(null, 100);
            try
            {
                if (!File.Exists(path)) return defaults;
                var saved = new JavaScriptSerializer().Deserialize<ThemeSettings>(File.ReadAllText(path));
                if (saved == null) return defaults;
                var settings = FromPreset(saved.Preset, saved.Opacity >= MinimumOpacity && saved.Opacity <= 100 ? saved.Opacity : 100);
                if (saved.Preset == Custom) settings.Preset = Custom;
                if (saved.Colors != null)
                    foreach (var role in Roles)
                    {
                        string hex;
                        if (saved.Colors.TryGetValue(role.Key, out hex) && hex != null && Regex.IsMatch(hex, @"^#[0-9a-fA-F]{6}$"))
                            settings.Colors[role.Key] = hex.ToUpperInvariant();
                    }
                return settings;
            }
            catch (Exception) { return defaults; }
        }

        public static void Save(string path, ThemeSettings settings)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(settings), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        public static void Apply(ThemeSettings settings)
        {
            foreach (var role in Roles) slots[role.Key].Color = Parse(settings.Colors[role.Key]);
        }
    }

    sealed partial class Widget
    {
        sealed class ColorPickerOwner : Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public ColorPickerOwner(Window window) { Handle = new System.Windows.Interop.WindowInteropHelper(window).Handle; }
        }

        readonly string themePath = Path.Combine(DataDirectory, "theme.json");
        ThemeSettings themeSettings;

        void ApplyTheme(ThemeSettings theme)
        {
            WidgetPalette.Apply(theme);
            Opacity = theme.Opacity / 100.0;
        }

        void ShowThemeSettings(object sender, RoutedEventArgs args)
        {
            var dialog = DialogWindow("主题与配色", 520);
            var layout = new DockPanel { Margin = new Thickness(18), LastChildFill = true };
            dialog.Content = layout;
            var bottom = new StackPanel { Margin = new Thickness(0, 11, 0, 0) };
            DockPanel.SetDock(bottom, Dock.Bottom);
            layout.Children.Add(bottom);
            var error = Label("", 12, ErrorColor);
            bottom.Children.Add(error);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            bottom.Children.Add(actions);
            var cancel = ButtonFor("取消");
            cancel.IsCancel = true;
            actions.Children.Add(cancel);
            var save = ButtonFor("保存");
            save.IsDefault = true;
            actions.Children.Add(save);

            var body = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
            layout.Children.Add(new ScrollViewer
            {
                Content = body, MaxHeight = Math.Min(650, SystemParameters.WorkArea.Height - 155),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            });
            body.Children.Add(Label("主题与配色", 19, Ink, true));
            var preset = new ComboBox
            {
                ItemsSource = WidgetPalette.Presets.Select(entry => entry.Name).Concat(new[] { WidgetPalette.Custom }),
                Margin = new Thickness(0, 8, 0, 8), Padding = new Thickness(5)
            };
            AutomationProperties.SetName(preset, "配色预设");
            body.Children.Add(preset);
            body.Children.Add(ThemePreview());

            var opacityRow = new DockPanel { Margin = new Thickness(0, 13, 0, 9) };
            var opacityLabel = Label("", 13, Ink, true);
            opacityLabel.Width = 110;
            DockPanel.SetDock(opacityLabel, Dock.Left);
            opacityRow.Children.Add(opacityLabel);
            var opacity = new Slider
            {
                Minimum = WidgetPalette.MinimumOpacity, Maximum = 100, TickFrequency = 1,
                IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(opacity, "窗口不透明度");
            opacityRow.Children.Add(opacity);
            body.Children.Add(opacityRow);

            var original = themeSettings;
            var draft = WidgetPalette.Copy(original);
            var swatches = new Dictionary<string, Button>();
            AddDetail(body, "点击色块打开调色盘。", Muted, false, 2);
            var palette = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            palette.Margin = new Thickness(0, 5, 0, 0);
            body.Children.Add(palette);
            foreach (var role in WidgetPalette.Roles)
            {
                var panel = new DockPanel { Margin = new Thickness(0, 0, 9, 5) };
                var swatch = new Button { Padding = new Thickness(5, 3, 5, 3), MinWidth = 77, Cursor = System.Windows.Input.Cursors.Hand };
                AutomationProperties.SetName(swatch, "修改" + role.Value);
                DockPanel.SetDock(swatch, Dock.Right);
                panel.Children.Add(swatch);
                var name = Label(role.Value, 12, Ink);
                name.VerticalAlignment = VerticalAlignment.Center;
                panel.Children.Add(name);
                palette.Children.Add(panel);
                swatches.Add(role.Key, swatch);
            }

            Action preview = () =>
            {
                ApplyTheme(draft);
                opacityLabel.Text = "不透明度 " + draft.Opacity + "%";
                foreach (var role in WidgetPalette.Roles)
                {
                    string hex = draft.Colors[role.Key];
                    var color = WidgetPalette.Parse(hex);
                    var button = swatches[role.Key];
                    button.Content = hex;
                    button.Background = new SolidColorBrush(color);
                    button.Foreground = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) >= 145 ? Ink : White;
                }
            };
            preset.SelectedItem = draft.Preset;
            opacity.Value = draft.Opacity;
            preset.SelectionChanged += (s, e) =>
            {
                string selected = preset.SelectedItem as string;
                if (selected == null) return;
                if (selected == WidgetPalette.Custom)
                {
                    draft.Preset = WidgetPalette.Custom;
                    return;
                }
                draft = WidgetPalette.FromPreset(selected, draft.Opacity);
                preview();
            };
            opacity.ValueChanged += (s, e) => { draft.Opacity = (int)opacity.Value; preview(); };
            foreach (var entry in swatches)
                entry.Value.Click += (s, e) =>
                {
                    var color = WidgetPalette.Parse(draft.Colors[entry.Key]);
                    using (var picker = new Forms.ColorDialog
                    {
                        FullOpen = true, SolidColorOnly = true,
                        Color = System.Drawing.Color.FromArgb(color.R, color.G, color.B)
                    })
                    {
                        if (picker.ShowDialog(new ColorPickerOwner(dialog)) != Forms.DialogResult.OK) return;
                        draft.Colors[entry.Key] = string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}",
                            picker.Color.R, picker.Color.G, picker.Color.B);
                    }
                    draft.Preset = WidgetPalette.Custom;
                    preset.SelectedItem = WidgetPalette.Custom;
                    preview();
                };

            bool saved = false;
            save.Click += (s, e) =>
            {
                try
                {
                    WidgetPalette.Save(themePath, draft);
                    themeSettings = draft;
                    saved = true;
                    dialog.Close();
                }
                catch (Exception) { error.Text = "无法保存主题，请检查本机设置目录。"; }
            };
            preview();
            try { dialog.ShowDialog(); }
            finally { if (!saved) ApplyTheme(original); }
        }

        static FrameworkElement ThemePreview()
        {
            var example = new Border { Background = Surface, BorderBrush = BorderColor, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8) };
            var content = new StackPanel();
            example.Child = content;
            var bar = new DockPanel { Background = Header, LastChildFill = true };
            var button = ButtonFor("设置");
            button.IsHitTestVisible = false;
            button.Focusable = false;
            button.Margin = new Thickness(6, 2, 6, 2);
            DockPanel.SetDock(button, Dock.Right);
            bar.Children.Add(button);
            var title = Label("今日日程", 14, HeaderMuted, true);
            title.Margin = new Thickness(9, 6, 0, 5);
            title.VerticalAlignment = VerticalAlignment.Center;
            bar.Children.Add(title);
            content.Children.Add(bar);
            var line = new StackPanel();
            line.Children.Add(Label("示例课程", 11, Accent, true));
            line.Children.Add(Label("示例任务", 13, Ink, true));
            AddDetail(line, "待完成", Muted, false, 1);
            content.Children.Add(new Border { Child = line, Background = White, BorderBrush = BorderColor,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(8) });
            return example;
        }
    }
}
