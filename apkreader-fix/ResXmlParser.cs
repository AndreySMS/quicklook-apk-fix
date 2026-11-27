using System;
using System.Collections.Generic;
using System.IO;
using ApkReader.Res;
using ApkReader.Utils;

namespace ApkReader;

public class ResXmlParser
{
	public enum XmlParserEventCode
	{
		NotStarted = 0,
		BadDocument = 1,
		StartDocument = 2,
		EndDocument = 3,
		Closed = 4,
		StartNamespace = 256,
		EndNamespace = 257,
		StartTag = 258,
		EndTag = 259,
		Text = 260
	}

	public class AttributeInfo
	{
		private readonly ResXmlParser _parser;

		public uint? NamespaceId { get; }

		public string Namespace => _parser.GetString(NamespaceId);

		public uint? NameId { get; }

		public string Name => _parser.GetString(NameId);

		public uint? ValueStringId { get; }

		public string ValueString => _parser.GetString(ValueStringId);

		public Res_value TypedValue { get; private set; }

		public AttributeInfo(ResXmlParser parser, ResXMLTree_attribute attribute)
		{
			_parser = parser;
			TypedValue = attribute.TypedValue;
			ValueStringId = attribute.RawValue.Index;
			NameId = attribute.Name.Index;
			NamespaceId = attribute.Namespace.Index;
		}
	}

	private readonly IEnumerator<XmlParserEventCode> _parserIterator;

	private List<ResXMLTree_attribute> _attributes;

	private object _currentExtension;

	private ResXMLTree_node _currentNode;

	private ResReader _reader;

	public ResStringPool Strings { get; private set; }

	public ResResourceMap ResourceMap { get; private set; }

	public XmlParserEventCode EventCode { get; private set; }

	public uint? CommentId => _currentNode?.Comment.Index;

	public string Comment => GetString(CommentId);

	public uint? LineNumber => _currentNode?.LineNumber;

	public uint? NamespacePrefixId => (_currentExtension as ResXMLTree_namespaceExt)?.Prefix.Index;

	public string NamespacePrefix => GetString(NamespacePrefixId);

	public uint? NamespaceUriId => (_currentExtension as ResXMLTree_namespaceExt)?.Uri.Index;

	public string NamespaceUri => GetString(NamespaceUriId);

	public uint? CDataId => (_currentExtension as ResXMLTree_cdataExt)?.Data.Index;

	public string CData => GetString(CDataId);

	public uint? ElementNamespaceId
	{
		get
		{
			if (_currentExtension is ResXMLTree_attrExt resXMLTree_attrExt)
			{
				return resXMLTree_attrExt.Namespace.Index;
			}
			return (_currentExtension as ResXMLTree_endElementExt)?.Namespace.Index;
		}
	}

	public string ElementNamespace => GetString(ElementNamespaceId);

	public uint? ElementNameId
	{
		get
		{
			if (_currentExtension is ResXMLTree_attrExt resXMLTree_attrExt)
			{
				return resXMLTree_attrExt.Name.Index;
			}
			return (_currentExtension as ResXMLTree_endElementExt)?.Name.Index;
		}
	}

	public string ElementName => GetString(ElementNameId);

	public uint? ElementIdIndex => (_currentExtension as ResXMLTree_attrExt)?.IdIndex;

	public AttributeInfo ElementId => GetAttribute(ElementIdIndex);

	public uint? ElementClassIndex => (_currentExtension as ResXMLTree_attrExt)?.ClassIndex;

	public AttributeInfo ElementClass => GetAttribute(ElementClassIndex);

	public uint? ElementStyleIndex => (_currentExtension as ResXMLTree_attrExt)?.StyleIndex;

	public AttributeInfo ElementStyle => GetAttribute(ElementStyleIndex);

	public uint AttributeCount
	{
		get
		{
			if (_attributes != null)
			{
				return (uint)_attributes.Count;
			}
			return 0u;
		}
	}

	public ResXmlParser(Stream source)
	{
		_reader = new ResReader(source);
		EventCode = XmlParserEventCode.NotStarted;
		_parserIterator = ParserIterator().GetEnumerator();
	}

	public void Restart()
	{
		throw new NotSupportedException();
	}

	public XmlParserEventCode Next()
	{
		if (_parserIterator.MoveNext())
		{
			EventCode = _parserIterator.Current;
			return _parserIterator.Current;
		}
		EventCode = XmlParserEventCode.EndDocument;
		return EventCode;
	}

	internal string GetString(uint? index)
	{
		if (!index.HasValue)
		{
			return string.Empty;
		}
		if (index < ResourceMap.ResouceIds.Count)
		{
			uint key = ResourceMap.ResouceIds[(int)index.Value];
			if (PublicValuesReader.Values.ContainsKey(key))
			{
				return PublicValuesReader.Values[key];
			}
		}
		return Strings.GetString(index);
	}

	public string GetString(ResStringPool_ref reference)
	{
		return GetString(reference.Index);
	}

	private void ClearState()
	{
		_currentNode = null;
		_currentExtension = null;
		_attributes = null;
	}

	private IEnumerable<XmlParserEventCode> ParserIterator()
	{
		while (true)
		{
			ClearState();
			if (_reader.BaseStream.Position >= _reader.BaseStream.Length)
			{
				break;
			}
			ResChunk_header resChunk_header;
			try
			{
				resChunk_header = _reader.ReadResChunk_header();
			}
			catch (EndOfStreamException)
			{
				break;
			}
			BoundedStream subStream = new BoundedStream(_reader.BaseStream, resChunk_header.Size - 8);
			ResReader subReader = new ResReader(subStream);
			switch (resChunk_header.Type)
			{
			case ResourceType.RES_XML_TYPE:
				yield return XmlParserEventCode.StartDocument;
				_reader = subReader;
				continue;
			case ResourceType.RES_STRING_POOL_TYPE:
			{
				ResStringPool_header header = subReader.ReadResStringPool_header(resChunk_header);
				Strings = subReader.ReadResStringPool(header);
				break;
			}
			case ResourceType.RES_XML_RESOURCE_MAP_TYPE:
			{
				ResResourceMap resourceMap = subReader.ReadResResourceMap(resChunk_header);
				ResourceMap = resourceMap;
				break;
			}
			case ResourceType.RES_XML_START_NAMESPACE_TYPE:
				_currentNode = subReader.ReadResXMLTree_node(resChunk_header);
				_currentExtension = subReader.ReadResXMLTree_namespaceExt();
				yield return XmlParserEventCode.StartNamespace;
				break;
			case ResourceType.RES_XML_END_NAMESPACE_TYPE:
				_currentNode = subReader.ReadResXMLTree_node(resChunk_header);
				_currentExtension = subReader.ReadResXMLTree_namespaceExt();
				yield return XmlParserEventCode.EndNamespace;
				break;
			case ResourceType.RES_XML_START_ELEMENT_TYPE:
			{
				_currentNode = subReader.ReadResXMLTree_node(resChunk_header);
				ResXMLTree_attrExt resXMLTree_attrExt = (ResXMLTree_attrExt)(_currentExtension = subReader.ReadResXMLTree_attrExt());
				_attributes = new List<ResXMLTree_attribute>();
				// Android reads the attributes at attributeStart with a stride of attributeSize (both are 20 in normal files).
				// Some packers pad them with junk bytes to confuse parsers that assume 20, so honor the real values.
				int attributesPadding = resXMLTree_attrExt.AttributeStart - 20;
				if (attributesPadding > 0)
				{
					subReader.ReadBytes(attributesPadding);
				}
				int attributeStridePadding = resXMLTree_attrExt.AttributeSize - 20;
				for (int i = 0; i < resXMLTree_attrExt.AttributeCount; i++)
				{
					_attributes.Add(subReader.ReadResXMLTree_attribute());
					if (attributeStridePadding > 0 && i < resXMLTree_attrExt.AttributeCount - 1)
					{
						subReader.ReadBytes(attributeStridePadding);
					}
				}
				yield return XmlParserEventCode.StartTag;
				break;
			}
			case ResourceType.RES_XML_END_ELEMENT_TYPE:
				_currentNode = subReader.ReadResXMLTree_node(resChunk_header);
				_currentExtension = subReader.ReadResXMLTree_endElementExt();
				yield return XmlParserEventCode.EndTag;
				break;
			case ResourceType.RES_XML_CDATA_TYPE:
				_currentNode = subReader.ReadResXMLTree_node(resChunk_header);
				_currentExtension = subReader.ReadResXMLTree_cdataExt();
				yield return XmlParserEventCode.Text;
				break;
			}
			_ = subStream.ReadFully().LongLength;
		}
	}

	public AttributeInfo GetAttribute(uint? index)
	{
		if (!index.HasValue || _attributes == null)
		{
			return null;
		}
		if (index >= _attributes.Count)
		{
			throw new ArgumentOutOfRangeException("index");
		}
		ResXMLTree_attribute attribute = _attributes[(int)index.Value];
		return new AttributeInfo(this, attribute);
	}

	public uint? IndexOfAttribute(string ns, string attribute)
	{
		uint? num = Strings.IndexOfString(ns);
		uint? num2 = Strings.IndexOfString(attribute);
		if (!num2.HasValue)
		{
			return null;
		}
		uint num3 = 0u;
		foreach (ResXMLTree_attribute attribute2 in _attributes)
		{
			if (attribute2.Namespace.Index == num && attribute2.Name.Index == num2)
			{
				return num3;
			}
			num3++;
		}
		return null;
	}

	public void Close()
	{
		if (EventCode != XmlParserEventCode.Closed)
		{
			EventCode = XmlParserEventCode.Closed;
			((IDisposable)_reader)?.Dispose();
		}
	}
}
