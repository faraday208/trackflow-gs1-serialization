using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Trackflow.API.Hosting;
using Trackflow.Domain.Entities;
using Trackflow.Infrastructure.Data;

namespace Trackflow.Tests;

/// <summary>The parent-row lock helper: lock write, missing-parent fallback, rollback, bounded retry and error translation.</summary>
public class ParentLockTests
{
    private sealed class FakeDeadlockException : Exception
    {
    }

    private static readonly ParentLockPolicy FakePolicy =
        new(MaxAttempts: 3, IsRetryable: ex => ex is FakeDeadlockException, Backoff: _ => TimeSpan.Zero);

    private static Product NewProduct(string gtin) => new()
    {
        Id = Guid.NewGuid(),
        CustomerId = TestDb.SeedCustomerId,
        GTIN = gtin,
        Name = "P"
    };

    [Fact]
    public async Task ExistingParent_RunsWork_StampsParent_AndCommits()
    {
        using var db = new TestDb();

        var result = await db.Context.WithParentLockAsync<Customer, string>(
            TestDb.SeedCustomerId, () => Task.FromResult("done"), () => "missing");

        Assert.Equal("done", result);
        var customer = await db.Context.Customers.AsNoTracking().SingleAsync(c => c.Id == TestDb.SeedCustomerId);
        Assert.NotNull(customer.UpdatedAt);
        Assert.Null(db.Context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task UnknownParent_SkipsWork_AndReturnsFallback()
    {
        using var db = new TestDb();
        var ran = false;

        var result = await db.Context.WithParentLockAsync<Customer, string>(
            Guid.NewGuid(), () => { ran = true; return Task.FromResult("done"); }, () => "missing");

        Assert.Equal("missing", result);
        Assert.False(ran);
        Assert.Null(db.Context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task SoftDeletedParent_CountsAsMissing_AndIsNotStamped()
    {
        using var db = new TestDb();
        var product = await db.Products.CreateAsync(new Trackflow.Shared.DTOs.CreateProductDto
        {
            CustomerId = TestDb.SeedCustomerId, GTIN = "4006381333931", Name = "P"
        });
        await db.Products.DeleteAsync(product.Id);
        var ran = false;

        var result = await db.Context.WithParentLockAsync<Product, bool>(
            product.Id, () => { ran = true; return Task.FromResult(true); }, () => false);

        Assert.False(result);
        Assert.False(ran);
    }

    [Fact]
    public async Task MissingParent_CanThrowTheCallersValidationError()
    {
        using var db = new TestDb();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => db.Context.WithParentLockAsync<Customer, int>(
            Guid.NewGuid(), () => Task.FromResult(1), () => throw new ArgumentException("Customer not found")));

        Assert.Equal("Customer not found", ex.Message);
        Assert.Null(db.Context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task FailingWork_RollsBackItsWrites_AndPropagatesTheError()
    {
        using var db = new TestDb();

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.Context.WithParentLockAsync<Customer, int>(
            TestDb.SeedCustomerId,
            async () =>
            {
                db.Context.Products.Add(NewProduct("4006381333931"));
                await db.Context.SaveChangesAsync();
                throw new InvalidOperationException("boom");
            },
            () => 0));

        db.Context.ChangeTracker.Clear();
        Assert.Equal(2, await db.Context.Products.CountAsync()); // only the two seeded products
        Assert.Null(db.Context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task DeadlockVictim_IsRetried_WithRolledBackWritesAndFreshTracker()
    {
        using var db = new TestDb();
        var attempts = 0;

        var result = await db.Context.WithParentLockAsync<Customer, int>(
            TestDb.SeedCustomerId,
            async () =>
            {
                attempts++;
                // Every attempt starts with an empty tracker: nothing of the failed run is left over
                Assert.Empty(db.Context.ChangeTracker.Entries<Product>());
                db.Context.Products.Add(NewProduct("4006381333931"));
                await db.Context.SaveChangesAsync();
                if (attempts < 3)
                    throw new FakeDeadlockException();
                return attempts;
            },
            () => -1,
            FakePolicy);

        Assert.Equal(3, result);
        db.Context.ChangeTracker.Clear();
        Assert.Equal(3, await db.Context.Products.CountAsync()); // seeded 2 + exactly one from the successful attempt
    }

    [Fact]
    public async Task DeadlockOnEveryAttempt_ThrowsConflict_AfterBoundedAttempts()
    {
        using var db = new TestDb();
        var attempts = 0;

        var ex = await Assert.ThrowsAsync<ConcurrencyConflictException>(() => db.Context.WithParentLockAsync<Customer, int>(
            TestDb.SeedCustomerId,
            () =>
            {
                attempts++;
                throw new FakeDeadlockException();
            },
            () => -1,
            FakePolicy));

        Assert.Equal(3, attempts);
        Assert.IsType<FakeDeadlockException>(ex.InnerException);
        Assert.Null(db.Context.Database.CurrentTransaction);
    }

    [Fact]
    public async Task NonRetryableError_IsNotRetried()
    {
        using var db = new TestDb();
        var attempts = 0;

        await Assert.ThrowsAsync<ArgumentException>(() => db.Context.WithParentLockAsync<Customer, int>(
            TestDb.SeedCustomerId,
            () =>
            {
                attempts++;
                throw new ArgumentException("validation");
            },
            () => -1,
            FakePolicy));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task InsideAnOuterTransaction_TheLockJoinsIt_AndNeverRetries()
    {
        using var db = new TestDb();
        await using var outer = await db.Context.Database.BeginTransactionAsync();
        var attempts = 0;

        await db.Context.WithParentLockAsync<Customer, int>(
            TestDb.SeedCustomerId,
            async () =>
            {
                db.Context.Products.Add(NewProduct("4006381333931"));
                await db.Context.SaveChangesAsync();
                return 1;
            },
            () => 0,
            FakePolicy);
        Assert.NotNull(db.Context.Database.CurrentTransaction); // the outer transaction is still ours to finish

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => db.Context.WithParentLockAsync<Customer, int>(
            TestDb.SeedCustomerId,
            () =>
            {
                attempts++;
                throw new FakeDeadlockException();
            },
            () => 0,
            FakePolicy));
        Assert.Equal(1, attempts);

        await outer.RollbackAsync();
        db.Context.ChangeTracker.Clear();
        Assert.Equal(2, await db.Context.Products.CountAsync());
    }

    [Fact]
    public void IsDeadlock_RecognisesOnlyDeadlockVictims()
    {
        Assert.False(ParentLockPolicy.IsDeadlock(new InvalidOperationException()));
        Assert.False(ParentLockPolicy.IsDeadlock(new DbUpdateException("x", new ArgumentException())));
    }

    [Fact]
    public async Task ConflictHandler_AnswersHttp409WithProblemDetails()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var handled = await new ConcurrencyConflictExceptionHandler().TryHandleAsync(
            context, new ConcurrencyConflictException("retry me"), CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        context.Response.Body.Position = 0;
        var problem = await System.Text.Json.JsonSerializer.DeserializeAsync<ProblemDetails>(context.Response.Body);
        Assert.Equal(409, problem!.Status);
        Assert.Equal("retry me", problem.Detail);
    }

    [Fact]
    public async Task ConflictHandler_IgnoresOtherExceptions()
    {
        var context = new DefaultHttpContext();

        var handled = await new ConcurrencyConflictExceptionHandler().TryHandleAsync(
            context, new InvalidOperationException(), CancellationToken.None);

        Assert.False(handled);
    }
}
