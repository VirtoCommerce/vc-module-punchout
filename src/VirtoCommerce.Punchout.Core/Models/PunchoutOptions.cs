using System.Collections.Generic;

namespace VirtoCommerce.Punchout.Core.Models;

public class PunchoutOptions
{
    /// <summary>
    /// 5 MB fits cXML documents with thousands of lines.
    /// </summary>
    public const long DefaultMaxRequestBodySize = 5 * 1024 * 1024;

    public IList<PunchoutConfiguration> Configurations { get; set; } = [];

    /// <summary>
    /// The largest cXML request body, in bytes, the cXML endpoint accepts.
    /// </summary>
    public long MaxRequestBodySize { get; set; } = DefaultMaxRequestBodySize;
}
