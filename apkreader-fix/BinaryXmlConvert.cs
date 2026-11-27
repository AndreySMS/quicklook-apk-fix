using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Xml;
using ApkReader.Res;

namespace ApkReader;

public static class BinaryXmlConvert
{
	private class XmlNamespace
	{
		public string Uri { get; set; }

		public string Prefix { get; set; }
	}

	public static XmlDocument ToXmlDocument(Stream source)
	{
		XmlDocument xmlDocument = new XmlDocument();
		ResXmlParser resXmlParser = new ResXmlParser(source);
		StringBuilder stringBuilder = new StringBuilder();
		using (StringWriter output = new StringWriter(stringBuilder))
		{
			using XmlWriter xmlWriter = XmlWriter.Create(output);
			XmlNamespace xmlNamespace = null;
			do
			{
				switch (resXmlParser.Next())
				{
				case ResXmlParser.XmlParserEventCode.NotStarted:
					throw new InvalidOperationException(resXmlParser.EventCode.ToString());
				case ResXmlParser.XmlParserEventCode.BadDocument:
					throw new InvalidOperationException(resXmlParser.EventCode.ToString());
				case ResXmlParser.XmlParserEventCode.StartDocument:
					xmlWriter.WriteStartDocument();
					break;
				case ResXmlParser.XmlParserEventCode.EndDocument:
					xmlWriter.WriteEndDocument();
					break;
				case ResXmlParser.XmlParserEventCode.StartNamespace:
					xmlNamespace = new XmlNamespace
					{
						Uri = resXmlParser.NamespaceUri,
						Prefix = resXmlParser.NamespacePrefix
					};
					break;
				case ResXmlParser.XmlParserEventCode.EndNamespace:
					xmlNamespace = null;
					break;
				case ResXmlParser.XmlParserEventCode.StartTag:
				{
					if (xmlNamespace != null && resXmlParser.ElementNamespace == xmlNamespace.Uri)
					{
						xmlWriter.WriteStartElement(xmlNamespace.Prefix, resXmlParser.ElementName, resXmlParser.ElementNamespace);
					}
					else
					{
						xmlWriter.WriteStartElement(resXmlParser.ElementName, resXmlParser.ElementNamespace);
					}
					if (resXmlParser.AttributeCount == 0)
					{
						break;
					}
					for (uint num = 0u; num < resXmlParser.AttributeCount; num++)
					{
						ResXmlParser.AttributeInfo attribute = resXmlParser.GetAttribute(num);
						string attributeName = attribute.Name;
						// Packers add decoy attributes whose "names" are not valid XML (e.g. " >\n  </manifest>\n  android:name").
						// Android ignores them, so do the same instead of failing the whole file.
						if (!IsValidXmlName(attributeName))
						{
							continue;
						}
						if (xmlNamespace != null && attribute.Namespace == xmlNamespace.Uri)
						{
							xmlWriter.WriteStartAttribute(xmlNamespace.Prefix, attributeName, attribute.Namespace);
						}
						else
						{
							xmlWriter.WriteStartAttribute(attributeName, attribute.Namespace);
						}
						xmlWriter.WriteString(FormatValue(resXmlParser, attribute.TypedValue));
						xmlWriter.WriteEndAttribute();
					}
					break;
				}
				case ResXmlParser.XmlParserEventCode.EndTag:
					xmlWriter.WriteEndElement();
					break;
				}
			}
			while (resXmlParser.EventCode != ResXmlParser.XmlParserEventCode.EndDocument);
		}
		xmlDocument.LoadXml(stringBuilder.ToString());
		return xmlDocument;
	}

	private static bool IsValidXmlName(string name)
	{
		if (string.IsNullOrEmpty(name))
		{
			return false;
		}
		try
		{
			XmlConvert.VerifyNCName(name);
			return true;
		}
		catch (XmlException)
		{
			return false;
		}
	}

	private static string FormatValue(ResXmlParser parser, Res_value value)
	{
		switch (value.DataType)
		{
		case global::ApkReader.Res.ValueType.TYPE_STRING:
			return parser.GetString(value.StringValue);
		case global::ApkReader.Res.ValueType.TYPE_NULL:
			return "null";
		case global::ApkReader.Res.ValueType.TYPE_FLOAT:
			return value.FloatValue.ToString("g");
		case global::ApkReader.Res.ValueType.TYPE_FRACTION:
		{
			int complexFractionUnit = (int)value.ComplexFractionUnit;
			return string.Format("{0:g}{1}", value.ComplexValue, (complexFractionUnit < 2) ? (new string[2] { "%", "%p" })[complexFractionUnit] : "?");
		}
		case global::ApkReader.Res.ValueType.TYPE_DIMENSION:
		{
			int complexFractionUnit = (int)value.ComplexDimensionUnit;
			return string.Format("{0:g}{1}", value.ComplexValue, (complexFractionUnit < 6) ? (new string[6] { "px", "dip", "sp", "pt", "in", "mm" })[complexFractionUnit] : "?");
		}
		case global::ApkReader.Res.ValueType.TYPE_INT_DEC:
			return $"{value.IntValue:d}";
		case global::ApkReader.Res.ValueType.TYPE_INT_HEX:
			return $"0x{value.IntValue:x}";
		case global::ApkReader.Res.ValueType.TYPE_INT_BOOLEAN:
			if (value.IntValue != 0)
			{
				return "true";
			}
			return "false";
		case global::ApkReader.Res.ValueType.TYPE_INT_COLOR_ARGB8:
		{
			Color colorValue = value.ColorValue;
			return string.Format("#{0:x2}{1:x2}{2:x2}{3:x2}", new object[4] { colorValue.A, colorValue.R, colorValue.G, colorValue.B });
		}
		case global::ApkReader.Res.ValueType.TYPE_INT_COLOR_ARGB4:
		{
			Color colorValue = value.ColorValue;
			return string.Format("#{0:x1}{1:x1}{2:x1}{3:x1}", new object[4]
			{
				colorValue.A / 51,
				colorValue.R / 51,
				colorValue.G / 51,
				colorValue.B / 51
			});
		}
		case global::ApkReader.Res.ValueType.TYPE_INT_COLOR_RGB8:
		{
			Color colorValue = value.ColorValue;
			return $"#{colorValue.R:x2}{colorValue.G:x2}{colorValue.B:x2}";
		}
		case global::ApkReader.Res.ValueType.TYPE_INT_COLOR_RGB4:
		{
			Color colorValue = value.ColorValue;
			return $"#{colorValue.R / 51:x1}{colorValue.G / 51:x1}{colorValue.B / 51:x1}";
		}
		case global::ApkReader.Res.ValueType.TYPE_REFERENCE:
		{
			uint? ident = value.ReferenceValue.Ident;
			if (!ident.HasValue)
			{
				return "@undef";
			}
			return $"@{ident.Value:x8}";
		}
		default:
			return $"({value.DataType}:{value.RawData:x8})";
		}
	}
}
