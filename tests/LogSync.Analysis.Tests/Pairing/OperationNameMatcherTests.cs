using LogSync.Analysis.Pairing;
using LogSync.Core.Models;

namespace LogSync.Analysis.Tests.Pairing;

public class OperationNameMatcherTests
{
    [Theory]
    [InlineData("InquireCustomer", "InquireCustomerResponse")]
    [InlineData("InquireCustomerRequest", "InquireCustomerResponse")]
    [InlineData("InquireCustomerRequestMessage", "InquireCustomerResponseMessage")]
    [InlineData("InquireCustomer", "InquireCustomerResult")]
    [InlineData("InquireCustomerRequest", "InquireCustomerRequestResponse")]
    [InlineData("inquirecustomer", "INQUIRECUSTOMERRESPONSE")]
    [InlineData("ns1:InquireCustomerRequestMessage", "a:InquireCustomerResponseMessage")]
    [InlineData("{http://tempuri.org/}GetOrder", "{http://tempuri.org/}GetOrderResponse")]
    [InlineData("http://tempuri.org/IOrderService/GetOrder", "http://tempuri.org/IOrderService/GetOrderResponse")]
    [InlineData("Company.Services.GetOrder", "GetOrderResult")]
    [InlineData(" GetOrder ", "GetOrderResponse")]
    [InlineData("GetOrder", "GetOrder")]
    [InlineData("Request", "Response")]
    public void Compatible(string request, string response) =>
        Assert.True(OperationNameMatcher.AreCompatible(request, response));

    [Theory]
    [InlineData("InquireCustomer", "InquireAddressResponse")]
    [InlineData("GetOrder", "GetOrderListResponse")]
    [InlineData("GetOrderResponse", "GetOrder")]
    [InlineData("InquireCustomerRequestMessage", "InquireCustomerRequestMessage2")]
    [InlineData(null, "XResponse")]
    [InlineData("X", null)]
    [InlineData("", "XResponse")]
    public void NotCompatible(string? request, string? response) =>
        Assert.False(OperationNameMatcher.AreCompatible(request, response));

    [Fact]
    public void Normalize_IsDirectionAware()
    {
        Assert.Equal("getorder", OperationNameMatcher.Normalize("GetOrderRequestMessage", LogDirection.Request));
        Assert.Equal("getorder", OperationNameMatcher.Normalize("GetOrderResponseMessage", LogDirection.Response));
        Assert.Equal("getorderresponse", OperationNameMatcher.Normalize("GetOrderResponse", LogDirection.Request));
        Assert.Null(OperationNameMatcher.Normalize("GetOrder", LogDirection.None));
        Assert.Null(OperationNameMatcher.Normalize("  ", LogDirection.Request));
    }
}
