using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace WallpaperStudio;

internal static class NativePropertyCommand
{
	private static readonly Regex PropertyKey = new Regex("\\A[A-Za-z0-9_]{1,128}\\z", RegexOptions.CultureInvariant);

	public static bool ValidKey(string key)
	{
		if (key != null)
		{
			return PropertyKey.IsMatch(key);
		}
		return false;
	}

	public static bool ValidValue(object value)
	{
		if (!(value is bool) && !(value is string) && !(value is int) && !(value is long) && !(value is decimal))
		{
			if (value is double d && !double.IsNaN(d))
			{
				return !double.IsInfinity(d);
			}
			return false;
		}
		return true;
	}

	public static string Encode(string json)
	{
		JavaScriptSerializer javaScriptSerializer = new JavaScriptSerializer
		{
			MaxJsonLength = 24000,
			RecursionLimit = 8
		};
		Dictionary<string, object> dictionary;
		try
		{
			dictionary = javaScriptSerializer.DeserializeObject(json) as Dictionary<string, object>;
		}
		catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
		{
			throw new ArgumentException("壁纸设置超出了可传输的大小或包含无效值。", ex);
		}
		if (dictionary == null || dictionary.Any((KeyValuePair<string, object> property) => !ValidKey(property.Key) || !ValidValue(property.Value)))
		{
			throw new ArgumentException("壁纸设置只能包含有效属性名和开关、数值或文本。");
		}
		string text = javaScriptSerializer.Serialize(dictionary);
		StringBuilder stringBuilder = new StringBuilder(text.Length);
		string text2 = text;
		foreach (char c in text2)
		{
			if (c == '~' || c > '\u007f')
			{
				StringBuilder stringBuilder2 = stringBuilder.Append("\\u");
				int num2 = c;
				stringBuilder2.Append(num2.ToString("X4", CultureInfo.InvariantCulture));
			}
			else
			{
				stringBuilder.Append(c);
			}
		}
		if (stringBuilder.Length > 24000)
		{
			throw new ArgumentException("壁纸设置太长。请缩短文本再试。");
		}
		return stringBuilder.ToString();
	}
}
