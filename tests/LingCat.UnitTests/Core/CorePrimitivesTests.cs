using LingCat.Core.Entities;
using LingCat.Core.Events;
using LingCat.Core.Results;
using LingCat.Core.ValueObjects;

namespace LingCat.UnitTests.Core;

public class ResultTests
{
    [Fact]
    public void Success_has_no_error()
    {
        var result = Result.Success();

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(Error.None, result.Error);
    }

    [Fact]
    public void Failure_carries_error()
    {
        var error = Error.NotFound("chat.not_found", "会话不存在");

        var result = Result.Failure(error);

        Assert.True(result.IsFailure);
        Assert.Equal(error, result.Error);
    }

    [Fact]
    public void SuccessOfT_exposes_value()
    {
        Result<int> result = 42;

        Assert.True(result.IsSuccess);
        Assert.Equal(42, result.Value);
    }

    [Fact]
    public void FailureOfT_throws_when_reading_value()
    {
        Result<int> result = Result.Failure<int>(Error.Failure("x", "failed"));

        Assert.Throws<InvalidOperationException>(() => result.Value);
    }

}

public class ValueObjectTests
{
    private sealed class Money : ValueObject
    {
        public Money(decimal amount, string currency)
        {
            Amount = amount;
            Currency = currency;
        }

        public decimal Amount { get; }

        public string Currency { get; }

        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return Amount;
            yield return Currency;
        }
    }

    [Fact]
    public void Value_objects_with_same_components_are_equal()
    {
        Assert.Equal(new Money(10, "CNY"), new Money(10, "CNY"));
        Assert.Equal(new Money(10, "CNY").GetHashCode(), new Money(10, "CNY").GetHashCode());
    }

    [Fact]
    public void Value_objects_with_different_components_are_not_equal()
    {
        Assert.NotEqual(new Money(10, "CNY"), new Money(10, "USD"));
    }
}

public class EntityTests
{
    private sealed class TestEntity(Guid id) : Entity<Guid>(id)
    {
    }

    private sealed record TestEvent : DomainEvent;

    private sealed class TestAggregate(Guid id) : AggregateRoot<Guid>(id)
    {
        public void Raise() => AddDomainEvent(new TestEvent());
    }

    [Fact]
    public void Entities_with_same_id_and_type_are_equal()
    {
        var id = Guid.NewGuid();

        Assert.Equal(new TestEntity(id), new TestEntity(id));
    }

    [Fact]
    public void Entities_with_different_ids_are_not_equal()
    {
        Assert.NotEqual(new TestEntity(Guid.NewGuid()), new TestEntity(Guid.NewGuid()));
    }

    [Fact]
    public void Aggregate_root_collects_domain_events()
    {
        var aggregate = new TestAggregate(Guid.NewGuid());

        aggregate.Raise();
        aggregate.Raise();

        Assert.Equal(2, aggregate.DomainEvents.Count);

        aggregate.ClearDomainEvents();

        Assert.Empty(aggregate.DomainEvents);
    }
}
