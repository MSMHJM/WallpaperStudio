using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace WallpaperStudio
{
    internal sealed partial class StudioForm
    {
        private readonly Button settingsButton = CreateButton("壁纸设置…", false);
        private List<WallpaperProperty> wallpaperProperties = new List<WallpaperProperty>();
        private readonly Dictionary<string, Dictionary<string, object>> settingsByWallpaper =
            new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, object> propertyOverrides = new Dictionary<string, object>();

        private string NativePropertyJson()
        {
            return propertyOverrides.Count == 0 ? null : new JavaScriptSerializer { MaxJsonLength = 24000 }.Serialize(propertyOverrides);
        }

        private void LoadWallpaperSettings(WallpaperItem item)
        {
            wallpaperProperties = WallpaperProperty.Read(item);
            Dictionary<string, object> saved;
            propertyOverrides = item != null && settingsByWallpaper.TryGetValue(item.DirectoryPath, out saved)
                ? saved : new Dictionary<string, object>();
        }

        private async void EditWallpaperSettings()
        {
            var item = Selected;
            if (item == null || wallpaperProperties.Count == 0 || operation != null) return;
            using (var dialog = new Form())
            using (var hints = new ToolTip())
            {
                dialog.Text = "壁纸设置 · " + item.Title;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.FormBorderStyle = FormBorderStyle.Sizable;
                dialog.MaximizeBox = dialog.MinimizeBox = dialog.ShowInTaskbar = false;
                dialog.Font = Font;
                dialog.BackColor = Surface;
                dialog.ForeColor = TextMain;
                dialog.MinimumSize = new Size(400, 260);
                dialog.ClientSize = new Size(560, Math.Max(200, Math.Min(490, 92 + wallpaperProperties.Count * 35)));
                var fields = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(12), ColumnCount = 2 };
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                var values = new List<Tuple<WallpaperProperty, Func<object>>>();
                foreach (var property in wallpaperProperties)
                {
                    var name = new Label { Text = property.Label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
                    int row = fields.RowCount++;
                    fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
                    fields.Controls.Add(name, 0, row);
                    if (property.Kind == "group")
                    {
                        name.ForeColor = SystemColors.HotTrack;
                        fields.SetColumnSpan(name, 2);
                        continue;
                    }
                    object previous;
                    if (!propertyOverrides.TryGetValue(property.Id, out previous)) previous = property.Initial;
                    Func<object> read;
                    var editor = CreatePropertyEditor(property, previous, out read);
                    editor.AccessibleName = property.Label;
                    fields.Controls.Add(editor, 1, row);
                    values.Add(Tuple.Create(property, read));
                    var hint = property.Label + " · " + property.Id;
                    if (!string.IsNullOrEmpty(property.Condition)) hint += "\n壁纸显示条件 " + property.Condition;
                    hints.SetToolTip(name, hint);
                    hints.SetToolTip(editor, hint);
                }
                var description = new Label
                {
                    Dock = DockStyle.Top, Height = 36, Padding = new Padding(12, 0, 12, 0),
                    TextAlign = ContentAlignment.MiddleLeft, ForeColor = TextMuted, BackColor = AccentSoft,
                    Text = "设置用于本工具的预览和导出。采集时请保持小红车运行。"
                };
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 7, 8, 5) };
                var accept = CreateButton("应用", false);
                accept.DialogResult = DialogResult.OK;
                var applyAndPreview = CreateButton("应用并预览", true);
                applyAndPreview.DialogResult = DialogResult.Yes;
                var reset = CreateButton("恢复作者默认值", false);
                reset.DialogResult = DialogResult.Retry;
                buttons.Controls.Add(accept);
                buttons.Controls.Add(applyAndPreview);
                buttons.Controls.Add(reset);
                var cancelSettings = CreateButton("取消", false);
                cancelSettings.DialogResult = DialogResult.Cancel;
                buttons.Controls.Add(cancelSettings);
                dialog.Controls.Add(fields);
                dialog.Controls.Add(description);
                dialog.Controls.Add(buttons);
                dialog.AcceptButton = accept;
                dialog.CancelButton = cancelSettings;
                var resultCode = dialog.ShowDialog(this);
                if (resultCode == DialogResult.OK || resultCode == DialogResult.Yes)
                {
                    var candidate = values.Select(entry => new { Property = entry.Item1, Value = entry.Item2() })
                        .Where(entry => !SameValue(entry.Value, entry.Property.Initial))
                        .ToDictionary(entry => entry.Property.Id, entry => entry.Value);
                    try { NativePropertyCommand.Encode(new JavaScriptSerializer().Serialize(candidate)); }
                    catch (ArgumentException ex) { ShowError("无法应用壁纸设置", ex); return; }
                    propertyOverrides = candidate;
                    settingsByWallpaper[item.DirectoryPath] = propertyOverrides;
                }
                else if (resultCode == DialogResult.Retry)
                {
                    settingsByWallpaper.Remove(item.DirectoryPath);
                    propertyOverrides = new Dictionary<string, object>();
                }
                else return;
                if (mode.Items.Count > 1) mode.SelectedIndex = 1;
                nativePreview = false;
                SetPreview(LoadCover(item));
                UpdatePointer();
                status.Text = propertyOverrides.Count > 0 ? "已应用 " + propertyOverrides.Count + " 项设置 · 可渲染预览或直接导出" : "已恢复壁纸作者的默认设置";
                if (resultCode == DialogResult.Yes) await PreviewAsync();
            }
        }

        private static bool SameValue(object left, object right)
        {
            return Equals(left, right) || (!(left is string) && !(right is string) && !(left is bool) && !(right is bool) &&
                WallpaperProperty.TryNumber(left, out var a) && WallpaperProperty.TryNumber(right, out var b) && a == b);
        }

        private static Control CreatePropertyEditor(WallpaperProperty property, object previous, out Func<object> read)
        {
            switch (property.Kind)
            {
                case "bool":
                    var check = new CheckBox { Checked = Equals(previous, true), Dock = DockStyle.Fill };
                    read = () => check.Checked;
                    return check;
                case "slider":
                    var number = new NumericUpDown
                    {
                        Minimum = property.Minimum, Maximum = property.Maximum, Increment = property.Step,
                        DecimalPlaces = property.Precision, Dock = DockStyle.Fill,
                        Value = Math.Max(property.Minimum, Math.Min(property.Maximum, (decimal)previous))
                    };
                    read = () => number.Value;
                    return number;
                case "combo":
                    var choices = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
                    choices.Items.AddRange(property.Options.Cast<object>().ToArray());
                    int index = property.Options.FindIndex(option => SameValue(option.Value, previous));
                    choices.SelectedIndex = Math.Max(index, 0);
                    read = () => ((WallpaperProperty.Option)choices.SelectedItem).Value;
                    return choices;
                case "color":
                    var initial = (string)previous;
                    var color = ParseColor(initial);
                    var pick = new Button { Text = "选择颜色…", UseVisualStyleBackColor = false, BackColor = color, ForeColor = color.GetBrightness() < .48 ? Color.White : Color.Black, Dock = DockStyle.Fill };
                    var serialized = initial;
                    pick.Click += (s, e) =>
                    {
                        using (var palette = new ColorDialog { Color = color, FullOpen = true })
                        {
                            if (palette.ShowDialog(pick.FindForm()) != DialogResult.OK) return;
                            color = palette.Color;
                            serialized = string.Join(" ", new[] { color.R, color.G, color.B }.Select(component =>
                                (component / 255d).ToString("0.######", CultureInfo.InvariantCulture)));
                            pick.BackColor = color;
                            pick.ForeColor = color.GetBrightness() < .48 ? Color.White : Color.Black;
                        }
                    };
                    read = () => serialized;
                    return pick;
                default:
                    var text = new TextBox { Text = (string)previous, MaxLength = 1024, Dock = DockStyle.Fill };
                    read = () => text.Text;
                    return text;
            }
        }

        private static Color ParseColor(string text)
        {
            var parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3 && parts.Take(3).All(component => WallpaperProperty.TryNumber(component, out _)))
            {
                int[] values = parts.Take(3).Select(component =>
                {
                    WallpaperProperty.TryNumber(component, out var value);
                    return (int)Math.Round(255 * Math.Max(0, Math.Min(1, value)));
                }).ToArray();
                return Color.FromArgb(values[0], values[1], values[2]);
            }
            return Color.White;
        }
    }

    internal sealed class WallpaperProperty
    {
        public string Id, Label, Kind, Condition;
        public object Initial;
        public int Order, Precision;
        public decimal Minimum, Maximum, Step;
        public List<Option> Options;

        internal sealed class Option
        {
            public string Label;
            public object Value;
            public override string ToString() { return Label; }
        }

        public static List<WallpaperProperty> Read(WallpaperItem item)
        {
            var properties = new List<WallpaperProperty>();
            if (item == null || (item.Kind != "Scene" && item.Kind != "Web")) return properties;
            try
            {
                var file = new FileInfo(Path.Combine(item.DirectoryPath, "project.json"));
                if (!file.Exists || file.Length > 2 * 1024 * 1024) return properties;
                var json = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 45 };
                var project = json.DeserializeObject(File.ReadAllText(file.FullName));
                var entries = Field(Field(project, "general"), "properties") as Dictionary<string, object>;
                if (entries == null) return properties;
                foreach (var entry in entries)
                {
                    if (!NativePropertyCommand.ValidKey(entry.Key)) continue;
                    var property = Parse(entry.Key, entry.Value);
                    if (property != null) properties.Add(property);
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException) { }
            return properties.OrderBy(property => property.Order).ToList();
        }

        private static WallpaperProperty Parse(string id, object definition)
        {
            string kind = Field(definition, "type") as string;
            string label = Field(definition, "text") as string;
            if (string.IsNullOrWhiteSpace(label)) label = id;
            if (label == "ui_browse_properties_scheme_color") label = "主题颜色";
            var property = new WallpaperProperty
            {
                Id = id, Kind = kind, Label = label, Condition = Field(definition, "condition") as string,
                Order = TryNumber(Field(definition, "order"), out var order) ? (int)order : int.MaxValue
            };
            var initial = Field(definition, "value");
            switch (kind)
            {
                case "group": return property;
                case "bool":
                    if (initial is bool) property.Initial = initial;
                    else if (TryNumber(initial, out var check) && (check == 0 || check == 1)) property.Initial = check == 1;
                    break;
                case "slider":
                    if (TryNumber(initial, out var value) && TryNumber(Field(definition, "min"), out property.Minimum) &&
                        TryNumber(Field(definition, "max"), out property.Maximum) && property.Maximum >= property.Minimum)
                    {
                        property.Initial = Math.Max(property.Minimum, Math.Min(property.Maximum, value));
                        property.Step = TryNumber(Field(definition, "step"), out var step) && step > 0 ? step : 1;
                        property.Precision = TryNumber(Field(definition, "precision"), out var precision) ? (int)Math.Max(0, Math.Min(8, precision)) : 2;
                    }
                    break;
                case "combo":
                    var items = Field(definition, "options") as IList;
                    if (items == null) break;
                    property.Options = new List<Option>();
                    foreach (var item in items)
                    {
                        var optionValue = Field(item, "value");
                        if (!NativePropertyCommand.ValidValue(optionValue)) continue;
                        property.Options.Add(new Option
                        {
                            Label = Field(item, "label") as string ?? Field(item, "text") as string ?? Convert.ToString(optionValue, CultureInfo.InvariantCulture),
                            Value = optionValue
                        });
                    }
                    if (property.Options.Count > 0)
                    {
                        var raw = Convert.ToString(initial, CultureInfo.InvariantCulture);
                        property.Initial = (property.Options.FirstOrDefault(option => Equals(option.Value, initial)) ??
                            property.Options.FirstOrDefault(option => Convert.ToString(option.Value, CultureInfo.InvariantCulture) == raw) ?? property.Options[0]).Value;
                    }
                    break;
                case "color": case "textinput": case "text":
                    property.Initial = initial as string ?? "";
                    break;
            }
            return property.Initial == null ? null : property;
        }

        private static object Field(object node, string name)
        {
            return node is Dictionary<string, object> map && map.TryGetValue(name, out var result) ? result : null;
        }

        internal static bool TryNumber(object value, out decimal result)
        {
            return decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float,
                CultureInfo.InvariantCulture, out result) && result >= -1000000000 && result <= 1000000000;
        }
    }

    internal static class NativePropertyCommand
    {
        private static readonly Regex PropertyKey = new Regex(@"\A[A-Za-z0-9_]{1,128}\z", RegexOptions.CultureInvariant);
        public static bool ValidKey(string key) { return key != null && PropertyKey.IsMatch(key); }
        public static bool ValidValue(object value)
        {
            return value is bool || value is string || value is int || value is long || value is decimal ||
                value is double number && !double.IsNaN(number) && !double.IsInfinity(number);
        }

        public static string Encode(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 24000, RecursionLimit = 8 };
            Dictionary<string, object> properties;
            try { properties = serializer.DeserializeObject(json) as Dictionary<string, object>; }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
            {
                throw new ArgumentException("壁纸设置超出了可传输的大小或包含无效值。", ex);
            }
            if (properties == null || properties.Any(property => !ValidKey(property.Key) || !ValidValue(property.Value)))
                throw new ArgumentException("壁纸设置只能包含有效属性名和开关、数值或文本。");
            // ASCII JSON escapes preserve Unicode through the native command parser and protect the RAW delimiter.
            var serialized = serializer.Serialize(properties);
            var escaped = new System.Text.StringBuilder(serialized.Length);
            foreach (char character in serialized)
            {
                if (character == '~' || character > 127)
                    escaped.Append("\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
                else escaped.Append(character);
            }
            if (escaped.Length > 24000) throw new ArgumentException("壁纸设置太长。请缩短文本再试。");
            return escaped.ToString();
        }
    }
}
