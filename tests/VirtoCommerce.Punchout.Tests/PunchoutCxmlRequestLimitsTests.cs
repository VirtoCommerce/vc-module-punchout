using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VirtoCommerce.Punchout.Core.Cxml;
using VirtoCommerce.Punchout.Core.Cxml.Models;
using VirtoCommerce.Punchout.Core.Cxml.Services;
using VirtoCommerce.Punchout.Core.Models;
using VirtoCommerce.Punchout.Data.Cxml.Services;
using VirtoCommerce.Punchout.Data.Validators;
using VirtoCommerce.Punchout.Web.Controllers.Api;
using Xunit;

namespace VirtoCommerce.Punchout.Tests;

[Trait("Category", "Unit")]
public class PunchoutCxmlRequestLimitsTests
{
    private const string SharedSecret = "secret-1";
    private const long SmallBodyLimit = 2048;

    private static string CreateRequestXml(string sharedSecret, int padding = 0) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE cXML SYSTEM "http://xml.cxml.org/schemas/cXML/1.2.014/cXML.dtd">
        <cXML payloadID="1@buyer.com" timestamp="2026-10-10T09:20:23-05:00">
          <Header>
            <From><Credential domain="NetworkID"><Identity>Buyer</Identity></Credential></From>
            <To><Credential domain="NetworkID"><Identity>Virto</Identity></Credential></To>
            <Sender>
              <Credential domain="NetworkID">
                <Identity>Test101</Identity>
                <SharedSecret>{sharedSecret}</SharedSecret>
              </Credential>
            </Sender>
          </Header>
          <Request>
            <OrderRequest>
              <OrderRequestHeader orderID="1" orderDate="2026-10-10T09:20:30-05:00" type="new" />
              {new string(' ', padding)}
            </OrderRequest>
          </Request>
        </cXML>
        """;

    // Controller

    [Fact]
    public async Task Process_BodyLargerThanLimit_IsRejectedWithoutParsing()
    {
        var xml = CreateRequestXml(SharedSecret, padding: (int)SmallBodyLimit);
        var (controller, serializer, dispatcher) = CreateController(xml, sendContentLength: true);

        var status = await ProcessAsync(controller);

        Assert.Equal(CxmlConstants.Status.BadRequestCode, status.Code);
        Assert.Equal(0, serializer.DeserializeCount);
        Assert.Equal(0, dispatcher.DispatchCount);
    }

    [Fact]
    public async Task Process_BodyLargerThanLimitWithoutContentLength_IsRejectedWithoutParsing()
    {
        var xml = CreateRequestXml(SharedSecret, padding: (int)SmallBodyLimit);
        var (controller, serializer, dispatcher) = CreateController(xml, sendContentLength: false);

        var status = await ProcessAsync(controller);

        Assert.Equal(CxmlConstants.Status.BadRequestCode, status.Code);
        Assert.Equal(0, serializer.DeserializeCount);
        Assert.Equal(0, dispatcher.DispatchCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Process_BodyWithinLimit_IsDispatched(bool sendContentLength)
    {
        var xml = CreateRequestXml(SharedSecret);
        var (controller, serializer, dispatcher) = CreateController(xml, sendContentLength);

        var status = await ProcessAsync(controller);

        Assert.Equal(CxmlConstants.Status.OkCode, status.Code);
        Assert.Equal(1, serializer.DeserializeCount);
        Assert.Equal(1, dispatcher.DispatchCount);
        Assert.Equal(xml, dispatcher.LastDocument.RawXml);
    }

    [Fact]
    public async Task Process_BodyExactlyAtLimit_IsDispatched()
    {
        var xml = CreateRequestXml(SharedSecret);
        var padding = (int)SmallBodyLimit - Encoding.UTF8.GetByteCount(xml);
        xml = CreateRequestXml(SharedSecret, padding);
        Assert.Equal(SmallBodyLimit, Encoding.UTF8.GetByteCount(xml));
        var (controller, _, dispatcher) = CreateController(xml, sendContentLength: false);

        var status = await ProcessAsync(controller);

        Assert.Equal(CxmlConstants.Status.OkCode, status.Code);
        Assert.Equal(1, dispatcher.DispatchCount);
    }

    [Fact]
    public void Options_MaxRequestBodySize_HasDefault()
    {
        Assert.Equal(PunchoutOptions.DefaultMaxRequestBodySize, new PunchoutOptions().MaxRequestBodySize);
        Assert.True(PunchoutOptions.DefaultMaxRequestBodySize > 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Validate_MaxRequestBodySizeNotPositive_Fails(long value)
    {
        var result = new PunchoutOptionsValidator().Validate(null, new PunchoutOptions { MaxRequestBodySize = value });

        Assert.True(result.Failed);
        Assert.Contains($"Punchout:{nameof(PunchoutOptions.MaxRequestBodySize)} must be greater than zero.", result.Failures);
    }

    // Serializer

    [Fact]
    public void Deserialize_DocumentLongerThanLimit_Throws()
    {
        var serializer = new CxmlSerializer(CreateOptions(SmallBodyLimit));
        var xml = CreateRequestXml(SharedSecret, padding: (int)SmallBodyLimit);

        Assert.ThrowsAny<XmlException>(() => serializer.Deserialize<CxmlDocument>(xml));
    }

    [Fact]
    public void Deserialize_DocumentWithinLimit_Succeeds()
    {
        var serializer = new CxmlSerializer(CreateOptions(SmallBodyLimit));

        var document = serializer.Deserialize<CxmlDocument>(CreateRequestXml(SharedSecret));

        Assert.Equal(SharedSecret, document.Header.Sender.Credential.SharedSecret);
    }

    [Fact]
    public void Deserialize_InternalEntity_IsNotExpanded()
    {
        var serializer = new CxmlSerializer(CreateOptions(SmallBodyLimit));
        const string xml = """
            <?xml version="1.0"?>
            <!DOCTYPE cXML [ <!ENTITY a "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"> ]>
            <cXML payloadID="&a;&a;&a;&a;&a;" />
            """;

        Assert.ThrowsAny<InvalidOperationException>(() => serializer.Deserialize<CxmlDocument>(xml));
    }

    // Dispatcher

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-secret")]
    public async Task Dispatch_SharedSecretMatchesNoConfiguration_IsRejectedBeforeTheHandler(string sharedSecret)
    {
        var handler = new FakeHandler();
        var dispatcher = CreateDispatcher(handler);
        var document = new CxmlSerializer().Deserialize<CxmlDocument>(CreateRequestXml(sharedSecret));

        var response = await dispatcher.DispatchAsync(document);

        Assert.Equal(CxmlConstants.Status.UnauthorizedCode, response.Response.Status.Code);
        Assert.Equal(0, handler.HandleCount);
    }

    [Fact]
    public async Task Dispatch_SharedSecretMatchesConfiguration_IsHandled()
    {
        var handler = new FakeHandler();
        var dispatcher = CreateDispatcher(handler);
        var document = new CxmlSerializer().Deserialize<CxmlDocument>(CreateRequestXml(SharedSecret));

        var response = await dispatcher.DispatchAsync(document);

        Assert.Equal(CxmlConstants.Status.OkCode, response.Response.Status.Code);
        Assert.Equal(1, handler.HandleCount);
    }

    [Fact]
    public async Task Dispatch_UnsupportedRequestWithWrongSharedSecret_IsUnauthorized()
    {
        var handler = new FakeHandler(canHandle: false);
        var dispatcher = CreateDispatcher(handler);
        var document = new CxmlSerializer().Deserialize<CxmlDocument>(CreateRequestXml("wrong-secret"));

        var response = await dispatcher.DispatchAsync(document);

        Assert.Equal(CxmlConstants.Status.UnauthorizedCode, response.Response.Status.Code);
    }

    [Fact]
    public async Task Dispatch_UnsupportedRequestWithMatchingSharedSecret_IsNotImplemented()
    {
        var handler = new FakeHandler(canHandle: false);
        var dispatcher = CreateDispatcher(handler);
        var document = new CxmlSerializer().Deserialize<CxmlDocument>(CreateRequestXml(SharedSecret));

        var response = await dispatcher.DispatchAsync(document);

        Assert.Equal(CxmlConstants.Status.NotImplementedCode, response.Response.Status.Code);
    }

    private static CxmlRequestDispatcher CreateDispatcher(ICxmlRequestHandler handler)
    {
        var options = Options.Create(new PunchoutOptions
        {
            Configurations =
            [
                new PunchoutConfiguration { Id = "config-1", StoreId = "store-1", SharedSecret = SharedSecret },
            ],
        });

        return new CxmlRequestDispatcher([handler], new CxmlResponseFactory(), options, NullLogger<CxmlRequestDispatcher>.Instance);
    }

    private static IOptions<PunchoutOptions> CreateOptions(long maxRequestBodySize)
    {
        return Options.Create(new PunchoutOptions { MaxRequestBodySize = maxRequestBodySize });
    }

    private static (PunchoutController Controller, CountingSerializer Serializer, FakeDispatcher Dispatcher) CreateController(string xml, bool sendContentLength)
    {
        var serializer = new CountingSerializer();
        var dispatcher = new FakeDispatcher();
        var bytes = Encoding.UTF8.GetBytes(xml);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Post;
        httpContext.Request.Body = new MemoryStream(bytes);
        httpContext.Request.ContentLength = sendContentLength ? bytes.Length : null;

        var controller = new PunchoutController(serializer, dispatcher, new CxmlResponseFactory(), CreateOptions(SmallBodyLimit), NullLogger<PunchoutController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };

        return (controller, serializer, dispatcher);
    }

    private static async Task<CxmlStatus> ProcessAsync(PunchoutController controller)
    {
        var result = Assert.IsType<ContentResult>(await controller.Process());
        var document = new CxmlSerializer().Deserialize<CxmlDocument>(result.Content);

        return document.Response.Status;
    }

    private sealed class CountingSerializer : ICxmlSerializer
    {
        private readonly CxmlSerializer _inner = new();

        public int DeserializeCount { get; private set; }

        public T Deserialize<T>(string xml)
        {
            DeserializeCount++;

            return _inner.Deserialize<T>(xml);
        }

        public string Serialize<T>(T value) => _inner.Serialize(value);
    }

    private sealed class FakeDispatcher : ICxmlRequestDispatcher
    {
        private readonly CxmlResponseFactory _responseFactory = new();

        public int DispatchCount { get; private set; }

        public CxmlDocument LastDocument { get; private set; }

        public Task<CxmlDocument> DispatchAsync(CxmlDocument document)
        {
            DispatchCount++;
            LastDocument = document;

            return Task.FromResult(_responseFactory.CreateResponse(CxmlConstants.Status.OkCode, CxmlConstants.Status.OkText));
        }
    }

    private sealed class FakeHandler(bool canHandle = true) : ICxmlRequestHandler
    {
        private readonly CxmlResponseFactory _responseFactory = new();

        public int HandleCount { get; private set; }

        public bool CanHandle(CxmlDocument document) => canHandle;

        public Task<CxmlDocument> HandleAsync(CxmlDocument document)
        {
            HandleCount++;

            return Task.FromResult(_responseFactory.CreateResponse(CxmlConstants.Status.OkCode, CxmlConstants.Status.OkText));
        }
    }
}
