using FluentValidation;
using Microsoft.AspNetCore.Mvc.Filters;
using PeopleCore.Application.Common.Exceptions;

namespace PeopleCore.API.Filters;

/// <summary>
/// Runs every registered FluentValidation validator for the action's arguments before the action executes.
/// Failures become a 400 problem response with per-field errors (via <see cref="AppValidationException"/>).
/// </summary>
public sealed class ValidationFilter(IServiceProvider services) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var errors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var argument in context.ActionArguments.Values)
        {
            if (argument is null) continue;
            var validatorType = typeof(IValidator<>).MakeGenericType(argument.GetType());
            if (services.GetService(validatorType) is not IValidator validator) continue;

            var result = await validator.ValidateAsync(new ValidationContext<object>(argument), context.HttpContext.RequestAborted);
            foreach (var failure in result.Errors)
            {
                var key = string.IsNullOrEmpty(failure.PropertyName) ? "request" : char.ToLowerInvariant(failure.PropertyName[0]) + failure.PropertyName[1..];
                if (!errors.TryGetValue(key, out var list)) errors[key] = list = [];
                list.Add(failure.ErrorMessage);
            }
        }

        if (errors.Count > 0)
            throw new AppValidationException(errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));

        await next();
    }
}
