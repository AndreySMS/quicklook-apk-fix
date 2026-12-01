using System;
using System.IO;
using ApkReader.Arsc;
using ApkReader.Res;

namespace ApkReader;

public static class ArscReader
{
	public static ArscFile Read(Stream stream)
	{
		ArscFile arscFile = new ArscFile();
		using ResReader resReader = new ResReader(stream);
		ResChunk_header resChunk_header = resReader.ReadResChunk_header();
		if (resChunk_header.Type != ResourceType.RES_TABLE_TYPE)
		{
			throw new ApkReaderException("No RES_TABLE_TYPE found!");
		}
		if (resChunk_header.Size != stream.Length)
		{
			throw new ApkReaderException("The buffer size not matches to the resource table size.");
		}
		arscFile.Length = resChunk_header.Size;
		ResTable_header resTable_header = resReader.ReadResTable_header(resChunk_header);
		ResStringPool_header header = resReader.ReadResStringPool_header(resReader.ReadResChunk_header());
		ResStringPool globalStringPool = resReader.ReadResStringPool(header);
		arscFile.GlobalStringPool = globalStringPool;
		for (int i = 0; i < resTable_header.PackageCount; i++)
		{
			ArscPackage arscPackage = new ArscPackage();
			arscFile.Packages.Add(arscPackage);
			resChunk_header = resReader.ReadResChunk_header();
			long num = stream.Position - 8 + resChunk_header.Size;
			if (resChunk_header.Type != ResourceType.RES_TABLE_PACKAGE_TYPE)
			{
				throw new ApkReaderException();
			}
			ResTable_package resTable_package = resReader.ReadResTable_package(resChunk_header);
			arscPackage.Id = resTable_package.Id;
			arscPackage.Name = resTable_package.Name.TrimEnd(new char[1]);
			resChunk_header = resReader.ReadResChunk_header();
			if (resChunk_header.Type != ResourceType.RES_STRING_POOL_TYPE)
			{
				throw new ApkReaderException();
			}
			arscPackage.TypeStringPool = resReader.ReadResStringPool(resReader.ReadResStringPool_header(resChunk_header));
			resChunk_header = resReader.ReadResChunk_header();
			if (resChunk_header.Type != ResourceType.RES_STRING_POOL_TYPE)
			{
				throw new ApkReaderException();
			}
			arscPackage.KeyStringPool = resReader.ReadResStringPool(resReader.ReadResStringPool_header(resChunk_header));
			do
			{
				resChunk_header = resReader.ReadResChunk_header();
				switch (resChunk_header.Type)
				{
				case ResourceType.RES_TABLE_TYPE_SPEC_TYPE:
				{
					ResTable_typeSpec resTable_typeSpec = resReader.ReadResTable_typeSpec(resChunk_header);
					arscPackage.TypeSpecsData = new uint[resTable_typeSpec.EntryCount];
					for (int m = 0; m < resTable_typeSpec.EntryCount; m++)
					{
						arscPackage.TypeSpecsData[m] = resReader.ReadUInt32();
					}
					break;
				}
				case ResourceType.RES_TABLE_TYPE_TYPE:
				{
					ResTable_type resTable_type = resReader.ReadResTable_type(resChunk_header);
					ArscTable arscTable = new ArscTable
					{
						Config = resTable_type.Config
					};
					arscPackage.Tables.Add(arscTable);
					int[] array = new int[resTable_type.EntryCount];
					for (int j = 0; j < resTable_type.EntryCount; j++)
					{
						array[j] = resReader.ReadInt32();
					}
					ResTable_entry[] array2 = new ResTable_entry[resTable_type.EntryCount];
					for (int k = 0; k < resTable_type.EntryCount; k++)
					{
						if (array[k] == -1)
						{
							continue;
						}
						uint value = (resTable_package.Id << 24) | (resTable_type.RawID << 16) | (uint)k;
						if (((array2[k] = resReader.ReadResTable_entry()).Flags & EntryFlags.FLAG_COMPLEX) == 0)
						{
							Res_value value2 = resReader.ReadRes_value();
							arscTable.Values[Convert.ToUInt32(value)] = value2;
							continue;
						}
						resReader.ReadInt32();
						int num2 = resReader.ReadInt32();
						for (int l = 0; l < num2; l++)
						{
							resReader.ReadUInt32();
							resReader.ReadRes_value();
						}
					}
					break;
				}
				default:
					// Chunks that are not needed here (the dynamic reference table RES_TABLE_LIBRARY_TYPE 0x203, the overlayable
					// and staged alias chunks 0x204-0x206, ...) are skipped instead of failing the whole file.
					if (resChunk_header.Size < 8)
					{
						throw new ApkReaderException($"Unknow Data Type : {resChunk_header.Type}");
					}
					stream.Position = stream.Position - 8 + resChunk_header.Size;
					break;
				}
			}
			while (stream.Position < num);
		}
		return arscFile;
	}

	public static ArscFile Read(string path)
	{
		using FileStream stream = File.OpenRead(path);
		return Read(stream);
	}
}
