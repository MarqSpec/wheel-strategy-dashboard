namespace MarqSpec.WheelStrategyDashboard.Api;

// reference: CONVENTIONS.md §4.3;
/// <summary>The one place an exception escaping an endpoint becomes a response.</summary>
public static class ApiErrors
{
    /// <summary>
    /// Registers the handler for requests that cannot be bound, and makes binding failures throw in every
    /// environment (the framework throws only in Development otherwise, and answers an empty 400 elsewhere), so each
    /// is answered as a problem.
    /// </summary>
    public static IServiceCollection AddApiErrors(this IServiceCollection services)
    {
        services.AddExceptionHandler<BadRequestExceptionHandler>();
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        return services;
    }

    /// <summary>
    /// Runs the registered <see cref="Microsoft.AspNetCore.Diagnostics.IExceptionHandler"/>s, which turn a domain
    /// exception into its categorized problem; anything else is a bug, logged by the middleware and answered with
    /// a 500 that carries no detail.
    /// </summary>
    /// <remarks>
    /// A write whose body is not sent as JSON is refused by routing with an empty 415 before any handler runs; it is
    /// answered with the same problem the binder's own 415 gets, so every refusal carries a body.
    /// </remarks>
    public static IApplicationBuilder UseApiErrors(this IApplicationBuilder app) =>
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            ExceptionHandler = context => TypedResults.Problem(
                    statusCode: StatusCodes.Status500InternalServerError,
                    title: "Error",
                    detail: "Error: the request failed; retry later.")
                .ExecuteAsync(context),
        })
        .UseStatusCodePages(context => context.HttpContext.Response.StatusCode == StatusCodes.Status415UnsupportedMediaType
            ? NotJson().ExecuteAsync(context.HttpContext)
            : Task.CompletedTask);

    /// <summary>The problem for a body not sent as <c>application/json</c>: 415, and the type to send.</summary>
    public static IResult NotJson() => TypedResults.Problem(
        statusCode: StatusCodes.Status415UnsupportedMediaType,
        title: "Validation",
        detail: "Validation: send the body as application/json.");
}
