using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace WallpaperStudio;

internal sealed class WallpaperProperty
{
	internal sealed class Option
	{
		public string Label;

		public object Value;

		public override string ToString()
		{
			return Label;
		}
	}

	public string Id;

	public string Label;

	public string Kind;

	public string Condition;

	public object Initial;

	public int Order;

	public int Precision;

	public decimal Minimum;

	public decimal Maximum;

	public decimal Step;

	public List<Option> Options;

	public static List<WallpaperProperty> Read(WallpaperItem item)
	{
		List<WallpaperProperty> list = new List<WallpaperProperty>();
		if (item == null || (item.Kind != "Scene" && item.Kind != "Web"))
		{
			return list;
		}
		try
		{
			FileInfo fileInfo = new FileInfo(Path.Combine(item.DirectoryPath, "project.json"));
			if (!fileInfo.Exists || fileInfo.Length > 2097152)
			{
				return list;
			}
			if (!(Field(Field(new JavaScriptSerializer
			{
				MaxJsonLength = 2097152,
				RecursionLimit = 45
			}.DeserializeObject(File.ReadAllText(fileInfo.FullName)), "general"), "properties") is Dictionary<string, object> dictionary))
			{
				return list;
			}
			foreach (KeyValuePair<string, object> item2 in dictionary)
			{
				if (NativePropertyCommand.ValidKey(item2.Key))
				{
					WallpaperProperty wallpaperProperty = Parse(item2.Key, item2.Value);
					if (wallpaperProperty != null)
					{
						list.Add(wallpaperProperty);
					}
				}
			}
		}
		catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is IOException || ex is UnauthorizedAccessException)
		{
		}
		return list.OrderBy((WallpaperProperty property) => property.Order).ToList();
	}

	private static WallpaperProperty Parse(string id, object definition)
	{
		string text = Field(definition, "type") as string;
		string text2 = Field(definition, "text") as string;
		if (string.IsNullOrWhiteSpace(text2))
		{
			text2 = id;
		}
		if (text2 == "ui_browse_properties_scheme_color")
		{
			text2 = "主题颜色";
		}
		decimal result;
		WallpaperProperty wallpaperProperty = new WallpaperProperty
		{
			Id = id,
			Kind = text,
			Label = text2,
			Condition = (Field(definition, "condition") as string),
			Order = (TryNumber(Field(definition, "order"), out result) ? ((int)result) : int.MaxValue)
		};
		object initial = Field(definition, "value");
		switch (text)
		{
		case "group":
			return wallpaperProperty;
		case "bool":
		{
			decimal result5;
			if (initial is bool)
			{
				wallpaperProperty.Initial = initial;
			}
			else if (TryNumber(initial, out result5) && (result5 == 0m || result5 == 1m))
			{
				wallpaperProperty.Initial = result5 == 1m;
			}
			break;
		}
		case "slider":
		{
			if (TryNumber(initial, out var result2) && TryNumber(Field(definition, "min"), out wallpaperProperty.Minimum) && TryNumber(Field(definition, "max"), out wallpaperProperty.Maximum) && wallpaperProperty.Maximum >= wallpaperProperty.Minimum)
			{
				wallpaperProperty.Initial = Math.Max(wallpaperProperty.Minimum, Math.Min(wallpaperProperty.Maximum, result2));
				wallpaperProperty.Step = ((TryNumber(Field(definition, "step"), out var result3) && result3 > 0m) ? result3 : 1m);
				wallpaperProperty.Precision = (TryNumber(Field(definition, "precision"), out var result4) ? ((int)Math.Max(0m, Math.Min(8m, result4))) : 2);
			}
			break;
		}
		case "combo":
			if (!(Field(definition, "options") is IList list))
			{
				break;
			}
			wallpaperProperty.Options = new List<Option>();
			foreach (object item in list)
			{
				object obj = Field(item, "value");
				if (NativePropertyCommand.ValidValue(obj))
				{
					wallpaperProperty.Options.Add(new Option
					{
						Label = ((Field(item, "label") as string) ?? (Field(item, "text") as string) ?? Convert.ToString(obj, CultureInfo.InvariantCulture)),
						Value = obj
					});
				}
			}
			if (wallpaperProperty.Options.Count > 0)
			{
				string raw = Convert.ToString(initial, CultureInfo.InvariantCulture);
				wallpaperProperty.Initial = (wallpaperProperty.Options.FirstOrDefault((Option option) => object.Equals(option.Value, initial)) ?? wallpaperProperty.Options.FirstOrDefault((Option option) => Convert.ToString(option.Value, CultureInfo.InvariantCulture) == raw) ?? wallpaperProperty.Options[0]).Value;
			}
			break;
		case "color":
		case "text":
		case "textinput":
			wallpaperProperty.Initial = (initial as string) ?? "";
			break;
		}
		if (wallpaperProperty.Initial != null)
		{
			return wallpaperProperty;
		}
		return null;
	}

	private static object Field(object node, string name)
	{
		if (!(node is Dictionary<string, object> dictionary) || !dictionary.TryGetValue(name, out var value))
		{
			return null;
		}
		return value;
	}

	internal static bool TryNumber(object value, out decimal result)
	{
		if (decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out result) && result >= -1000000000m)
		{
			return result <= 1000000000m;
		}
		return false;
	}
}
