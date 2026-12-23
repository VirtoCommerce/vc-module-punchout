using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Serialization;
using Microsoft.Extensions.Options;
using VirtoCommerce.Punchout.Core.Cxml;
using VirtoCommerce.Punchout.Core.Cxml.Models;
using VirtoCommerce.Punchout.Core.Cxml.Services;
using VirtoCommerce.Punchout.Core.Models;

namespace VirtoCommerce.Punchout.Data.Cxml.Services;

public class CxmlSerializer : ICxmlSerializer
{
    private readonly XmlReaderSettings _readerSettings;

    private static readonly XmlWriterSettings _writerSettings = new()
    {
        Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        Indent = true,
        OmitXmlDeclaration = false,
    };

    private static readonly XmlSerializerNamespaces _emptyNamespaces = new([XmlQualifiedName.Empty]);

    public CxmlSerializer()
        : this(Options.Create(new PunchoutOptions()))
    {
    }

    public CxmlSerializer(IOptions<PunchoutOptions> options)
    {
        _readerSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            // A character takes at least one byte, so a body within the size limit is never cut
            MaxCharactersInDocument = options.Value.MaxRequestBodySize,
        };
    }

    public T Deserialize<T>(string xml)
    {
        var serializer = new XmlSerializer(typeof(T));

        using var stringReader = new StringReader(xml);
        using var xmlReader = XmlReader.Create(stringReader, _readerSettings);

        return (T)serializer.Deserialize(xmlReader);
    }

    public string Serialize<T>(T value)
    {
        var serializer = new XmlSerializer(typeof(T));

        using var stream = new MemoryStream();

        using (var writer = XmlWriter.Create(stream, _writerSettings))
        {
            if (value is CxmlDocument)
            {
                writer.WriteDocType(CxmlConstants.RootElementName, pubid: null, CxmlConstants.DtdSystemId, subset: null);
            }

            serializer.Serialize(writer, value, _emptyNamespaces);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
