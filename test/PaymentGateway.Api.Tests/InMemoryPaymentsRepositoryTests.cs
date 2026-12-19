using PaymentGateway.Api.Domain;
using PaymentGateway.Api.Models;
using PaymentGateway.Api.Infrastructure;

namespace PaymentGateway.Api.Tests;

public class InMemoryPaymentsRepositoryTests
{
    private static Payment NewPayment() =>
        new(Guid.NewGuid(), PaymentStatus.Authorized, "8877", 4, 2027, "GBP", 1050, "auth");



    [Fact]
    public void Add_DuplicateId_Throws()
    {
        var repository = new InMemoryPaymentsRepository();
        var payment = NewPayment();
        repository.Add(payment);

        var ex = Assert.Throws<InvalidOperationException>(() => repository.Add(payment with { Amount = 1 }));
        Assert.Contains(payment.Id.ToString(), ex.Message);
        Assert.Equal(1050, repository.Get(payment.Id)!.Amount);
    }

}
