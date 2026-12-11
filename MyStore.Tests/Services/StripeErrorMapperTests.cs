using FluentAssertions;
using MyStore.Services;
using Stripe;
using Xunit;

namespace MyStore.Tests.Services;

public class StripeErrorMapperTests
{
    [Theory]
    [InlineData("expired_card", "Your card has expired. Please use a different card.")]
    [InlineData("card_declined", "Your card was declined. Please try a different card or contact your bank.")]
    [InlineData("incorrect_cvc", "The security code (CVC) is incorrect. Please check and try again.")]
    [InlineData("insufficient_funds", "Your card has insufficient funds. Please try a different card.")]
    public void ToUserFriendlyMessage_WithDeclineCode_ReturnsMappedMessage(string declineCode, string expectedMessage)
    {
        var stripeError = new StripeError { DeclineCode = declineCode, Message = "Technical message" };
        var ex = new StripeException(System.Net.HttpStatusCode.BadRequest, stripeError, "Technical");

        var result = StripeErrorMapper.ToUserFriendlyMessage(ex);

        result.Should().Be(expectedMessage);
    }

    [Theory]
    [InlineData("card_declined", "Your card was declined. Please try a different card or contact your bank.")]
    [InlineData("expired_card", "Your card has expired. Please use a different card.")]
    [InlineData("api_connection_error", "We couldn't connect to the payment processor. Please try again in a moment.")]
    public void ToUserFriendlyMessage_WithCode_ReturnsMappedMessage(string code, string expectedMessage)
    {
        var stripeError = new StripeError { Code = code, Message = "Technical message" };
        var ex = new StripeException(System.Net.HttpStatusCode.BadRequest, stripeError, "Technical");

        var result = StripeErrorMapper.ToUserFriendlyMessage(ex);

        result.Should().Be(expectedMessage);
    }

    [Fact]
    public void ToUserFriendlyMessage_WithNullStripeError_ReturnsFallbackMessage()
    {
        var ex = new StripeException("Technical error message");

        var result = StripeErrorMapper.ToUserFriendlyMessage(ex);

        result.Should().Be("Technical error message");
    }

    [Theory]
    [InlineData("invalid_cvc", "The security code (CVC) is incorrect. Please check and try again.")]
    [InlineData("incorrect_number", "The card number is invalid. Please check and try again.")]
    [InlineData("invalid_number", "The card number is invalid. Please check and try again.")]
    [InlineData("authentication_required", "Additional verification is required. Please try again or use a different card.")]
    [InlineData("processing_error", "There was a problem processing your card. Please try again.")]
    [InlineData("rate_limit_exceeded", "Too many attempts. Please wait a moment and try again.")]
    public void ToUserFriendlyMessage_WithDeclineCode_RemainingMappedCodes_ReturnsMappedMessage(string declineCode, string expectedMessage)
    {
        var stripeError = new StripeError { DeclineCode = declineCode, Message = "Technical message" };
        var ex = new StripeException(System.Net.HttpStatusCode.BadRequest, stripeError, "Technical");

        var result = StripeErrorMapper.ToUserFriendlyMessage(ex);

        result.Should().Be(expectedMessage);
    }

    [Fact]
    public void ToUserFriendlyMessage_UnrecognizedDeclineCode_ReturnsGenericDeclineMessage()
    {
        var stripeError = new StripeError { DeclineCode = "some_future_code", Message = "Technical message" };
        var ex = new StripeException(System.Net.HttpStatusCode.BadRequest, stripeError, "Technical");

        var result = StripeErrorMapper.ToUserFriendlyMessage(ex);

        result.Should().Be("Your card was declined. Please try a different card or contact your bank.");
    }

    [Theory]
    [InlineData("incorrect_cvc", "The security code (CVC) is incorrect. Please check and try again.")]
    [InlineData("invalid_cvc", "The security code (CVC) is incorrect. Please check and try again.")]
    [InlineData("incorrect_number", "The card number is invalid. Please check and try again.")]
    [InlineData("invalid_number", "The card number is invalid. Please check and try again.")]
    [InlineData("resource_missing", "The payment method could not be found. Please try adding your card again.")]
    [InlineData("invalid_request_error", "There was a problem with your request. Please check your information and try again.")]
    [InlineData("api_error", "The payment processor is temporarily unavailable. Please try again in a moment.")]
    public void ToUserFriendlyMessage_WithCode_RemainingMappedCodes_ReturnsMappedMessage(string code, string expectedMessage)
    {
        var stripeError = new StripeError { Code = code, Message = "Technical message" };
        var ex = new StripeException(System.Net.HttpStatusCode.BadRequest, stripeError, "Technical");

        var result = StripeErrorMapper.ToUserFriendlyMessage(ex);

        result.Should().Be(expectedMessage);
    }

    [Fact]
    public void ToUserFriendlyMessage_UnrecognizedCode_ReturnsExceptionMessage()
    {
        var stripeError = new StripeError { Code = "some_future_code", Message = "Technical message" };
        var ex = new StripeException(System.Net.HttpStatusCode.BadRequest, stripeError, "Technical exception message");

        var result = StripeErrorMapper.ToUserFriendlyMessage(ex);

        result.Should().Be("Technical exception message");
    }
}
