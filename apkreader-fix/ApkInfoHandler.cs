using System;
using System.Collections.Generic;
using System.Globalization;
using System.Xml;
using ApkReader.Arsc;
using ApkReader.Res;
using ResValueType = ApkReader.Res.ValueType;

namespace ApkReader;

internal class ApkInfoHandler : IApkInfoHandler<ApkInfo>
{
	public const string AndroidNamespace = "http://schemas.android.com/apk/res/android";

	public void Execute(XmlDocument androidManifest, ArscFile resources, ApkInfo apkInfo)
	{
		XmlElement xmlElement = androidManifest.DocumentElement ?? throw new ApkReaderException("AndroidManifest.xml is empty");
		if (xmlElement.Name != "manifest")
		{
			throw new ApkReaderException("manifest is not root element.");
		}
		foreach (ArscPackage package in resources.Packages)
		{
			foreach (ArscTable table in package.Tables)
			{
				ResTable_config config = table.Config;
				string local = config.GetLocal();
				if (!string.IsNullOrEmpty(local) && !apkInfo.Locales.Contains(local))
				{
					apkInfo.Locales.Add(local);
				}
				if (config.ScreenTypeDensity != ConfigDensity.DENSITY_NONE && config.ScreenTypeDensity != ConfigDensity.DENSITY_DEFAULT)
				{
					string item = config.ScreenTypeDensity.ToString("D");
					if (!apkInfo.Densities.Contains(item))
					{
						apkInfo.Densities.Add(item);
					}
				}
			}
		}
		foreach (XmlAttribute attribute in xmlElement.Attributes)
		{
			switch (attribute.LocalName)
			{
			case "versionCode":
				apkInfo.VersionCode = attribute.Value;
				break;
			case "versionName":
				apkInfo.VersionName = attribute.Value;
				break;
			case "package":
				apkInfo.PackageName = attribute.Value;
				break;
			}
		}
		foreach (XmlNode childNode in xmlElement.ChildNodes)
		{
			switch (childNode.LocalName)
			{
			case "uses-sdk":
				if (childNode.Attributes == null)
				{
					break;
				}
				foreach (XmlAttribute attribute2 in childNode.Attributes)
				{
					string localName = attribute2.LocalName;
					if (!(localName == "minSdkVersion"))
					{
						if (localName == "targetSdkVersion")
						{
							apkInfo.TargetSdkVersion = attribute2.Value;
						}
					}
					else
					{
						apkInfo.MinSdkVersion = attribute2.Value;
					}
				}
				break;
			case "uses-permission":
				if (childNode.Attributes == null)
				{
					break;
				}
				foreach (XmlAttribute attribute3 in childNode.Attributes)
				{
					if (attribute3.LocalName == "name")
					{
						apkInfo.Permissions.Add(attribute3.Value);
					}
				}
				break;
			case "application":
			{
				if (childNode.Attributes != null)
				{
					foreach (XmlAttribute attribute4 in childNode.Attributes)
					{
						string localName = attribute4.LocalName;
						if (!(localName == "label") && !(localName == "icon"))
						{
							continue;
						}
						string value = attribute4.Value;
						if (string.IsNullOrEmpty(value) || !value.StartsWith("@") || !uint.TryParse(value.Substring(1), NumberStyles.HexNumber, null, out var result))
						{
							continue;
						}
						foreach (ArscPackage package2 in resources.Packages)
						{
							foreach (ArscTable table2 in package2.Tables)
							{
								if (!table2.Values.ContainsKey(result))
								{
									continue;
								}
								Res_value res_value = ResolveAlias(package2, table2, table2.Values[result]);
								if (res_value == null || res_value.DataType != ResValueType.TYPE_STRING)
								{
									continue;
								}
								string text = resources.GlobalStringPool.GetString(res_value.StringValue);
								string localName2 = attribute4.LocalName;
								if (!(localName2 == "label"))
								{
									if (localName2 == "icon")
									{
										ConfigDensity screenTypeDensity = table2.Config.ScreenTypeDensity;
										if (screenTypeDensity != ConfigDensity.DENSITY_DEFAULT && screenTypeDensity != ConfigDensity.DENSITY_NONE)
										{
											apkInfo.Icons[screenTypeDensity.ToString("D")] = text;
										}
										else
										{
											apkInfo.Icons["default"] = text;
										}
									}
								}
								else
								{
									string local2 = table2.Config.GetLocal();
									if (string.IsNullOrEmpty(local2))
									{
										apkInfo.Label = text;
									}
									else
									{
										apkInfo.Labels[local2] = text;
									}
								}
							}
						}
					}
				}
				if (apkInfo.Icons.Count > 0)
				{
					string text2 = null;
					int num = -1;
					string text3 = null;
					int num2 = -1;
					foreach (KeyValuePair<string, string> icon in apkInfo.Icons)
					{
						if (!int.TryParse(icon.Key, out var result2))
						{
							continue;
						}
						string value2 = icon.Value;
						if (value2 != null && (value2.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || value2.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || value2.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) || value2.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)))
						{
							if (result2 > num)
							{
								num = result2;
								text2 = value2;
							}
						}
						else if (value2 != null && value2.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && result2 > num2)
						{
							num2 = result2;
							text3 = value2;
						}
					}
					if (text2 != null)
					{
						apkInfo.Icon = text2;
					}
					else if (text3 != null)
					{
						apkInfo.Icon = text3;
					}
					else if (apkInfo.Icons.ContainsKey("default"))
					{
						apkInfo.Icon = apkInfo.Icons["default"];
					}
				}
				List<string> list = new List<string>();
				List<string> list2 = new List<string>();
				foreach (XmlNode childNode2 in childNode.ChildNodes)
				{
					if (!(childNode2.LocalName == "activity"))
					{
						continue;
					}
					string text4 = string.Empty;
					if (childNode2.Attributes != null)
					{
						foreach (XmlAttribute attribute5 in childNode2.Attributes)
						{
							if (attribute5.LocalName == "name")
							{
								text4 = attribute5.Value;
							}
						}
					}
					if (string.IsNullOrEmpty(text4))
					{
						continue;
					}
					foreach (XmlNode childNode3 in childNode2.ChildNodes)
					{
						foreach (XmlNode childNode4 in childNode3.ChildNodes)
						{
							if (childNode4.Attributes == null)
							{
								continue;
							}
							foreach (XmlAttribute attribute6 in childNode4.Attributes)
							{
								if (!(attribute6.LocalName == "name"))
								{
									continue;
								}
								string localName = attribute6.Value;
								if (!(localName == "android.intent.action.MAIN"))
								{
									if (localName == "android.intent.category.LAUNCHER")
									{
										list2.Add(text4);
									}
								}
								else
								{
									list.Add(text4);
								}
							}
						}
					}
				}
				List<string> list3 = new List<string>();
				foreach (string item2 in list)
				{
					if (list2.Contains(item2))
					{
						list3.Add(item2);
					}
				}
				if (list3.Count > 0)
				{
					apkInfo.LaunchableActivity = list3[0];
				}
				break;
			}
			}
		}
	}

	// A resource may be an alias of another resource, e.g. <string name="app_name">@string/app_name_real</string>.
	// Follow such references (with a depth limit) until a real value is reached.
	private static Res_value ResolveAlias(ArscPackage package, ArscTable table, Res_value value)
	{
		for (int depth = 0; depth < 10 && value != null && value.DataType == ResValueType.TYPE_REFERENCE; depth++)
		{
			uint id = value.RawData;
			Res_value next;
			if (!table.Values.TryGetValue(id, out next))
			{
				next = null;
				foreach (ArscTable other in package.Tables)
				{
					if (string.IsNullOrEmpty(other.Config.GetLocal()) && other.Values.TryGetValue(id, out var candidate))
					{
						next = candidate;
						break;
					}
				}
			}
			value = next;
		}
		return value;
	}
}
