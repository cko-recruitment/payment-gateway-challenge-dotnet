using System.Text.Json.Serialization;

using Microsoft.AspNetCore.Mvc;

using PaymentGateway.Api.Bank;
using PaymentGateway.Api.Infrastructure;
using PaymentGateway.Api.Models.Responses;
using PaymentGateway.Api.Services;
using PaymentGateway.Api.Validation;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        // Fields that don't apply to an outcome (e.g. payment fields on a Rejected response) are left out.
        o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    })
    .ConfigureApiBehaviorOptions(o =>
    {
        // Malformed JSON (e.g. a decimal amount or a string where a number is expected) is also a Rejected payment,
        // in the same response shape.
        o.InvalidModelStateResponseFactory = context =>
            new BadRequestObjectResult(PaymentMappings.Rejected(PaymentMappings.MalformedRequestErrors(context.ModelState)));
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IPaymentsRepository, InMemoryPaymentsRepository>();
builder.Services.AddSingleton(typeof(IKeyValueStore<,>), typeof(InMemoryKeyValueStore<,>));
builder.Services.AddSingleton<IdempotencyStore>();
builder.Services.AddSingleton<PaymentRequestValidator>();
builder.Services.AddScoped<PaymentService>();

builder.Services.AddHttpClient<IBankClient, BankClient>(client =>
{
    var baseUrl = builder.Configuration["Bank:BaseUrl"]
                  ?? throw new InvalidOperationException("Configuration value 'Bank:BaseUrl' is missing.");
    client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    // The bank is called once per payment (no automatic retries), so this is the longest a merchant waits on the bank.
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetValue("Bank:TimeoutSeconds", 10.0));
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.MapControllers();

app.Run();

// Exposes Program to WebApplicationFactory in the test project.
public partial class Program { }
