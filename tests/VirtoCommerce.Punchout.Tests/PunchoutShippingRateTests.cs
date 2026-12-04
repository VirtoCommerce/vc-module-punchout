using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using VirtoCommerce.CartModule.Core.Model;
using VirtoCommerce.CoreModule.Core.Common;
using VirtoCommerce.Punchout.Core.Models;
using VirtoCommerce.Punchout.ExperienceApi.Services;
using VirtoCommerce.ShippingModule.Core.Model;
using VirtoCommerce.ShippingModule.Core.Model.Search;
using VirtoCommerce.ShippingModule.Core.Services;
using Xunit;

namespace VirtoCommerce.Punchout.Tests;

public class PunchoutShippingRateTests
{
    private const string MethodCode = "FixedRate";

    [Fact]
    public async Task GetShippingRateAsync_SearchesOnlyTheConfiguredMethod()
    {
        var searchService = new FakeShippingMethodsSearchService([new TestShippingMethod("Other"), new TestShippingMethod(MethodCode)]);
        var service = new TestOrderService(searchService);

        var rate = await service.GetRate(MethodCode);

        Assert.Equal(MethodCode, rate?.ShippingMethod?.Code);
        var criteria = Assert.Single(searchService.Requests);
        Assert.Equal([MethodCode], criteria.Codes);
        Assert.Equal("Store", criteria.StoreId);
        Assert.NotEqual(int.MaxValue, criteria.Take);
    }

    [Fact]
    public async Task GetShippingRateAsync_WithoutConfiguredMethod_DoesNotSearch()
    {
        var searchService = new FakeShippingMethodsSearchService([new TestShippingMethod(MethodCode)]);
        var service = new TestOrderService(searchService);

        var rate = await service.GetRate(null);

        Assert.Null(rate);
        Assert.Empty(searchService.Requests);
    }

    private sealed class TestOrderService(IShippingMethodsSearchService shippingMethodsSearchService)
        : PunchoutCustomerOrderService(null, null, null, null, shippingMethodsSearchService, null, null, NullLogger<PunchoutCustomerOrderService>.Instance)
    {
        public Task<ShippingRate> GetRate(string methodCode)
        {
            var context = new PunchoutOrderRequestHandlerContext
            {
                Configuration = new PunchoutConfiguration { DefaultShipmentMethodCode = methodCode },
            };

            return GetShippingRateAsync(context, new ShoppingCart { StoreId = "Store", Currency = "USD" }, new Shipment());
        }
    }

    private sealed class FakeShippingMethodsSearchService(List<ShippingMethod> methods) : IShippingMethodsSearchService
    {
        public List<ShippingMethodsSearchCriteria> Requests { get; } = [];

        public Task<ShippingMethodsSearchResult> SearchAsync(ShippingMethodsSearchCriteria criteria, bool clone = true)
        {
            Requests.Add(criteria);

            var found = methods.Where(x => criteria.Codes.Count == 0 || criteria.Codes.Contains(x.Code)).ToList();

            return Task.FromResult(new ShippingMethodsSearchResult
            {
                TotalCount = found.Count,
                Results = [.. found.Skip(criteria.Skip).Take(criteria.Take)],
            });
        }
    }

    private sealed class TestShippingMethod : ShippingMethod
    {
        public TestShippingMethod(string code)
            : base(code)
        {
            IsActive = true;
        }

        public override IEnumerable<ShippingRate> CalculateRates(IEvaluationContext context)
        {
            return [new ShippingRate { ShippingMethod = this }];
        }
    }
}
