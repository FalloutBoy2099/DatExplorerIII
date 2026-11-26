namespace DatExplorerIII.Services.Platform
{
	using System;
	using System.Collections.Generic;
	using System.Globalization;
	using System.Linq;
	using System.Reflection;
	using System.Security;
	using System.Text.Json;
	using Microsoft.Win32;
	using Models.Interface;

	/// <summary>
	/// The preferences in the registry, under HKEY_CURRENT_USER: one value per setting, with the registry type that fits it (a DWORD
	/// for a flag or a whole number, a string for a text or a decimal number, a multi-string for a list of texts, and the JSON of
	/// the setting for the others), so that they can be read and changed with the registry editor.
	/// </summary>
	public sealed class RegistrySettingsStore : ISettingsStore
	{
		/// <summary>The key of the program: HKEY_CURRENT_USER\SOFTWARE\FALLOUT\DatExplorerIII.</summary>
		public const String DefaultKey = @"SOFTWARE\FALLOUT\DatExplorerIII";

		private static readonly PropertyInfo[] Properties = typeof(SettingsData)
			.GetProperties(BindingFlags.Public | BindingFlags.Instance)
			.Where(property => property.CanRead && property.CanWrite)
			.ToArray();

		private readonly String _key;

		/// <param name="key">The key under HKEY_CURRENT_USER.</param>
		public RegistrySettingsStore(String key = DefaultKey)
		{
			_key = key;
		}

		public Boolean Exists
		{
			get
			{
				try
				{
					using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_key);
					return key != null && Properties.Any(property => key.GetValue(property.Name) != null);
				}
				catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or System.IO.IOException)
				{
					return false;
				}
			}
		}

		public String? Read()
		{
			try
			{
				using RegistryKey? key = Registry.CurrentUser.OpenSubKey(_key);
				if (key == null)
					return null;

				Dictionary<String, Object?> members = [];
				foreach (PropertyInfo property in Properties)
				{
					if (key.GetValue(property.Name) is not { } value)
						continue;

					if (ToJsonValue(property.PropertyType, value, key.GetValueKind(property.Name)) is { } converted)
						members[property.Name] = converted;
				}

				return members.Count == 0 ? null : JsonSerializer.Serialize(members);
			}
			catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or System.IO.IOException)
			{
				return null;
			}
		}

		public void Write(String json)
		{
			try
			{
				using JsonDocument document = JsonDocument.Parse(json);
				if (document.RootElement.ValueKind != JsonValueKind.Object)
					return;

				using RegistryKey key = Registry.CurrentUser.CreateSubKey(_key);
				foreach (PropertyInfo property in Properties)
				{
					if (!document.RootElement.TryGetProperty(property.Name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
					{
						// A setting that has no value (the extensions to show, when all are shown) has no value in the registry either.
						key.DeleteValue(property.Name, false);
						continue;
					}

					SetValue(key, property, element);
				}
			}
			catch (Exception exception) when (exception is SecurityException or UnauthorizedAccessException or System.IO.IOException or JsonException)
			{
				// Preferences are a convenience: losing them must not disturb the user.
			}
		}

		private static void SetValue(RegistryKey key, PropertyInfo property, JsonElement element)
		{
			Type type = property.PropertyType;
			if (type == typeof(Boolean) && element.ValueKind is JsonValueKind.True or JsonValueKind.False)
			{
				key.SetValue(property.Name, element.GetBoolean() ? 1 : 0, RegistryValueKind.DWord);
			}
			else if (type == typeof(Int32) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out Int32 number))
			{
				key.SetValue(property.Name, number, RegistryValueKind.DWord);
			}
			else if (type == typeof(String) && element.ValueKind == JsonValueKind.String)
			{
				key.SetValue(property.Name, element.GetString()!, RegistryValueKind.String);
			}
			else if (type == typeof(Double) && element.ValueKind == JsonValueKind.Number)
			{
				key.SetValue(property.Name, element.GetDouble().ToString("R", CultureInfo.InvariantCulture), RegistryValueKind.String);
			}
			else if (type == typeof(List<String>) && element.ValueKind == JsonValueKind.Array && element.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String))
			{
				key.SetValue(property.Name, element.EnumerateArray().Select(item => item.GetString()!).ToArray(), RegistryValueKind.MultiString);
			}
			else
			{
				key.SetValue(property.Name, element.GetRawText(), RegistryValueKind.String);
			}
		}

		/// <summary>The JSON value of a registry value for a setting of the given type; null when the value does not fit it (the setting keeps its default).</summary>
		private static Object? ToJsonValue(Type type, Object value, RegistryValueKind kind)
		{
			if (type == typeof(Boolean))
				return kind == RegistryValueKind.DWord ? (Int32)value != 0 : null;

			if (type == typeof(Int32))
				return kind == RegistryValueKind.DWord ? (Int32)value : null;

			if (type == typeof(String))
				return kind is RegistryValueKind.String or RegistryValueKind.ExpandString ? (String)value : null;

			if (type == typeof(Double))
				return kind == RegistryValueKind.String && Double.TryParse((String)value, NumberStyles.Float, CultureInfo.InvariantCulture, out Double number) ? number : null;

			if (type == typeof(List<String>) && kind == RegistryValueKind.MultiString)
				return (String[])value;

			if (kind != RegistryValueKind.String)
				return null;

			// The other settings are the JSON of their value; text that is not JSON leaves the setting at its default.
			try
			{
				using JsonDocument document = JsonDocument.Parse((String)value);
				return document.RootElement.Clone();
			}
			catch (JsonException)
			{
				return null;
			}
		}
	}
}
