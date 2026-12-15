using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace NodiaApi.Knowledge;

/// <summary>
/// Hindrar MVC från att läsa in multipart-formuläret under model binding (före action).
/// Då läser action själv formuläret och kan svara korrekt (413 för stora filer, 400 för trasiga)
/// i stället för att felet blir ett generiskt modellfel. Samma mönster som Microsofts
/// dokumentation för stora filuppladdningar.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class DisableFormValueModelBindingAttribute : Attribute, IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var factories = context.ValueProviderFactories;
        factories.RemoveType<FormValueProviderFactory>();
        factories.RemoveType<FormFileValueProviderFactory>();
        factories.RemoveType<JQueryFormValueProviderFactory>();
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
