using PaymentGateway.Api.Extensions;
using PaymentGateway.Api.Services;
using PaymentGateway.Api.Validation;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddSwaggerDocumentation();

builder.Services.AddSingleton<PaymentsRepository>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddScoped<PaymentRequestValidationHelper>();

builder.Services.AddBankClient(builder.Configuration);

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();