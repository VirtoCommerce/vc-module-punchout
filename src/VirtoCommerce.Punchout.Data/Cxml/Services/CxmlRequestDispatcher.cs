using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VirtoCommerce.Punchout.Core.Cxml;
using VirtoCommerce.Punchout.Core.Cxml.Models;
using VirtoCommerce.Punchout.Core.Cxml.Services;
using VirtoCommerce.Punchout.Core.Models;
using VirtoCommerce.Punchout.Data.Services;

namespace VirtoCommerce.Punchout.Data.Cxml.Services;

public partial class CxmlRequestDispatcher : ICxmlRequestDispatcher
{
    private readonly IEnumerable<ICxmlRequestHandler> _handlers;
    private readonly ICxmlResponseFactory _responseFactory;
    private readonly IOptions<PunchoutOptions> _options;
    private readonly ILogger<CxmlRequestDispatcher> _logger;

    [Obsolete("Use the constructor with IOptions<PunchoutOptions>.")]
    public CxmlRequestDispatcher(
        IEnumerable<ICxmlRequestHandler> handlers,
        ICxmlResponseFactory responseFactory,
        ILogger<CxmlRequestDispatcher> logger)
        : this(handlers, responseFactory, options: null, logger)
    {
    }

    public CxmlRequestDispatcher(
        IEnumerable<ICxmlRequestHandler> handlers,
        ICxmlResponseFactory responseFactory,
        IOptions<PunchoutOptions> options,
        ILogger<CxmlRequestDispatcher> logger)
    {
        _handlers = handlers;
        _responseFactory = responseFactory;
        _options = options;
        _logger = logger;
    }

    public virtual async Task<CxmlDocument> DispatchAsync(CxmlDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (document.Request is null)
        {
            LogNoRequestElement(document.PayloadId);

            return _responseFactory.CreateResponse(CxmlConstants.Status.BadRequestCode, CxmlConstants.Status.BadRequestText,
                "The cXML document has no Request element.");
        }

        // Rejected before the handler maps the document
        if (!IsAuthenticated(document))
        {
            LogNotAuthenticated();

            return _responseFactory.CreateResponse(CxmlConstants.Status.UnauthorizedCode, CxmlConstants.Status.UnauthorizedText);
        }

        var handler = FindHandler(document);

        if (handler is null)
        {
            LogRequestTypeNotSupported(document.PayloadId);

            return _responseFactory.CreateResponse(CxmlConstants.Status.NotImplementedCode, CxmlConstants.Status.NotImplementedText,
                "The request type is not supported.");
        }

        return await handler.HandleAsync(document);
    }

    /// <summary>
    /// Returns true when the sender's shared secret matches a configuration. The handlers check all credentials.
    /// </summary>
    protected virtual bool IsAuthenticated(CxmlDocument document)
    {
        if (_options is null)
        {
            return true;
        }

        var sharedSecret = document.Header?.Sender?.Credential?.SharedSecret;

        return PunchoutConfigurationMatcher.FindBySharedSecret(_options.Value.Configurations, sharedSecret) is not null;
    }

    protected virtual ICxmlRequestHandler FindHandler(CxmlDocument document)
    {
        // The last registered handler wins
        return _handlers.LastOrDefault(x => x.CanHandle(document));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "cXML document '{PayloadId}' has no Request element.")]
    private partial void LogNoRequestElement(string payloadId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "cXML request is rejected: the shared secret does not match any configuration.")]
    private partial void LogNotAuthenticated();

    [LoggerMessage(Level = LogLevel.Warning, Message = "cXML document '{PayloadId}' has a request type that is not supported.")]
    private partial void LogRequestTypeNotSupported(string payloadId);
}
