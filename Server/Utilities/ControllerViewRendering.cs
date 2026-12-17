namespace RevolutionaryWebApp.Server.Utilities;

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewEngines;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;

public static class ControllerViewRendering
{
    /// <summary>
    ///   Renders a Razor view to a string (for example to be able to cache the rendered HTML)
    /// </summary>
    /// <param name="controller">The controller rendering the view</param>
    /// <param name="viewName">Name of the view, looked up the same way as with <c>View(name)</c></param>
    /// <param name="model">Model to pass to the view</param>
    /// <returns>The rendered HTML</returns>
    public static async Task<string> RenderViewToString(this Controller controller, string viewName, object model)
    {
        var engine = controller.HttpContext.RequestServices.GetRequiredService<ICompositeViewEngine>();

        var result = engine.FindView(controller.ControllerContext, viewName, true);
        if (!result.Success)
            throw new InvalidOperationException($"Could not find view {viewName}");

        // Use separate view data to not affect anything else using the controller's view data
        var viewData = new ViewDataDictionary(controller.ViewData)
        {
            Model = model,
        };

        await using var writer = new StringWriter();
        var context = new ViewContext(controller.ControllerContext, result.View, viewData, controller.TempData,
            writer, new HtmlHelperOptions());

        await result.View.RenderAsync(context);
        return writer.ToString();
    }
}
