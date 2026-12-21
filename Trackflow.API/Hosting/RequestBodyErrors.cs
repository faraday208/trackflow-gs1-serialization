using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Trackflow.API.Hosting;

/// <summary>
/// Tidies the model state of a request body that could not be bound, before it becomes the 400 problem details.
/// <list type="bullet">
/// <item>A body that omits a <c>required</c> member makes System.Text.Json throw; MVC files that exception under the
/// key <c>$</c> with the member names inside the message. It is turned into one error per member, keyed by the
/// property name and worded like the framework's own message for a null value (<c>The LotNumber field is
/// required.</c>), so that a missing field and a null field look the same.</item>
/// <item>When the body could not be bound at all, MVC also reports the body parameter itself as required
/// (<c>"dto": ["The dto field is required."]</c>). That is a consequence of the real error, not a second one; it
/// is removed whenever another error explains the failure.</item>
/// </list>
/// </summary>
public static partial class RequestBodyErrors
{
    // "JSON deserialization for type 'T' was missing required properties including: 'a', 'b'." (System.Text.Json; pinned by tests)
    [GeneratedRegex("missing required properties including: (?<names>.*)\\.$", RegexOptions.Singleline)]
    private static partial Regex MissingRequiredMessage();

    [GeneratedRegex("'(?<name>[^']+)'")]
    private static partial Regex QuotedName();

    public static void Normalize(ActionContext context)
    {
        var modelState = context.ModelState;
        var body = context.ActionDescriptor.Parameters.FirstOrDefault(p => p.BindingInfo?.BindingSource == BindingSource.Body);

        if (modelState.TryGetValue("$", out var root))
        {
            var missing = root.Errors
                .Select(e => MissingRequiredMessage().Match(e.Exception?.Message ?? e.ErrorMessage))
                .Where(m => m.Success)
                .SelectMany(m => QuotedName().Matches(m.Groups["names"].Value).Select(n => n.Groups["name"].Value))
                .ToList();

            if (missing.Count > 0)
            {
                modelState.Remove("$");
                foreach (var jsonName in missing)
                {
                    var name = body?.ParameterType.GetProperty(jsonName, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)?.Name ?? jsonName;
                    modelState.AddModelError(name, $"The {name} field is required.");
                }
            }
        }

        // Only the parameter's own entry is removed, and only when something else explains the failure
        if (body is not null && modelState.TryGetValue(body.Name, out var parameter) && modelState.ErrorCount > parameter.Errors.Count)
            modelState.Remove(body.Name);
    }
}
