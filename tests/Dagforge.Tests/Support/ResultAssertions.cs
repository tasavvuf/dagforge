using Dagforge.Domain.Primitives;
using FluentAssertions;

namespace Dagforge.Tests.Support;

/// <summary>Assertion helpers that keep tests focused on behaviour instead of plumbing.</summary>
internal static class ResultAssertions
{
    public static T AssertSuccess<T>(this Result<T> result)
    {
        result.IsSuccess.Should().BeTrue($"expected success but got: {result.Error}");
        return result.Value;
    }

    public static void AssertSuccess(this Result result) =>
        result.IsSuccess.Should().BeTrue($"expected success but got: {result.Error}");

    public static Error AssertFailure(this Result result)
    {
        result.IsFailure.Should().BeTrue("expected a domain failure");
        result.Error.Should().NotBeNull();
        return result.Error!;
    }

    public static Error AssertFailure<T>(this Result<T> result)
    {
        result.IsFailure.Should().BeTrue("expected a domain failure");
        result.Error.Should().NotBeNull();
        return result.Error!;
    }
}
