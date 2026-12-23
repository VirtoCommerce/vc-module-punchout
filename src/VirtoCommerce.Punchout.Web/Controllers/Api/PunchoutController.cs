using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtoCommerce.Punchout.Core.Cxml;
using VirtoCommerce.Punchout.Core.Cxml.Models;
using VirtoCommerce.Punchout.Core.Cxml.Services;
using VirtoCommerce.Punchout.Core.Models;

namespace VirtoCommerce.Punchout.Web.Controllers.Api;

[Authorize]
[Route("api/punchout/cxml")]
public partial class PunchoutController : Controller
{
    private const int ReadBufferSize = 16 * 1024;

    private readonly ICxmlSerializer _serializer;
    private readonly ICxmlRequestDispatcher _dispatcher;
    private readonly ICxmlResponseFactory _responseFactory;
    private readonly PunchoutOptions _options;
    private readonly ILogger<PunchoutController> _logger;

    [Obsolete("Use the constructor with IOptions<PunchoutOptions>.")]
    public PunchoutController(
        ICxmlSerializer serializer,
        ICxmlRequestDispatcher dispatcher,
        ICxmlResponseFactory responseFactory,
        ILogger<PunchoutController> logger)
        : this(serializer, dispatcher, responseFactory, Options.Create(new PunchoutOptions()), logger)
    {
    }

    [ActivatorUtilitiesConstructor]
    public PunchoutController(
        ICxmlSerializer serializer,
        ICxmlRequestDispatcher dispatcher,
        ICxmlResponseFactory responseFactory,
        IOptions<PunchoutOptions> options,
        ILogger<PunchoutController> logger)
    {
        _serializer = serializer;
        _dispatcher = dispatcher;
        _responseFactory = responseFactory;
        _options = options.Value;
        _logger = logger;
    }

    // POST: api/punchout/cxml
    [HttpPost]
    [AllowAnonymous]
    public async Task<IActionResult> Process()
    {
        var xml = await ReadBodyAsync(_options.MaxRequestBodySize);

        if (xml is null)
        {
            LogRequestTooLarge(_options.MaxRequestBodySize);

            return CxmlResponse(_responseFactory.CreateResponse(CxmlConstants.Status.BadRequestCode, CxmlConstants.Status.BadRequestText,
                $"The request body exceeds {_options.MaxRequestBodySize} bytes."));
        }

        CxmlDocument request;

        try
        {
            request = _serializer.Deserialize<CxmlDocument>(xml);
            request.RawXml = xml;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            LogDeserializationFailed(ex);

            return CxmlResponse(_responseFactory.CreateResponse(CxmlConstants.Status.BadRequestCode, CxmlConstants.Status.BadRequestText,
                "The request body is not a well-formed cXML document."));
        }

        CxmlDocument response;

        try
        {
            response = await _dispatcher.DispatchAsync(request);
        }
        catch (Exception ex)
        {
            LogRequestFailed(ex, request.PayloadId);

            response = _responseFactory.CreateResponse(CxmlConstants.Status.InternalServerErrorCode, CxmlConstants.Status.InternalServerErrorText);
        }

        return CxmlResponse(response);
    }

    /// <summary>
    /// Returns the request body, or null when it is larger than the limit. The body is read no further than the limit.
    /// </summary>
    private async Task<string> ReadBodyAsync(long maxSize)
    {
        if (Request.ContentLength > maxSize)
        {
            return null;
        }

        using var body = new MemoryStream();
        var buffer = new byte[ReadBufferSize];
        int bytesRead;

        while ((bytesRead = await Request.Body.ReadAsync(buffer, HttpContext.RequestAborted)) > 0)
        {
            if (body.Length + bytesRead > maxSize)
            {
                return null;
            }

            body.Write(buffer, 0, bytesRead);
        }

        body.Position = 0;
        using var reader = new StreamReader(body);

        return await reader.ReadToEndAsync(HttpContext.RequestAborted);
    }

    /// <summary>
    /// cXML carries the outcome in the Status element of a 200 OK response,
    /// the caller always gets a cXML document rather than an HTTP error page.
    /// </summary>
    private ContentResult CxmlResponse(CxmlDocument response)
    {
        var responseXml = _serializer.Serialize(response);

        return Content(responseXml, "text/xml", Encoding.UTF8);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to deserialize a cXML request.")]
    private partial void LogDeserializationFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "cXML request is rejected: the body exceeds {MaxRequestBodySize} bytes.")]
    private partial void LogRequestTooLarge(long maxRequestBodySize);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to process cXML request '{PayloadId}'.")]
    private partial void LogRequestFailed(Exception ex, string payloadId);
}
