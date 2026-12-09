// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information

namespace DotNetNuke.Modules.MyAccount
{
    using System;
    using System.Collections.Generic;
    using System.Dynamic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Text.RegularExpressions;
    using System.Web;
    using System.Web.Hosting;
    using System.Web.WebPages;

    using DotNetNuke.Services.Localization;

    /// <summary>Renders host-authored Razor layouts with placement-specific section helpers.</summary>
    internal static class AccountRazor
    {
        /// <summary>Prefix for a published Razor layout in placement settings.</summary>
        internal const string Prefix = "razor:";

        /// <summary>Settings list value for creating a Razor layout.</summary>
        internal const string NewLayout = "(razor)";

        /// <summary>Virtual root for the bundled and portal-specific Razor views.</summary>
        internal const string DirectoryPath = "~/DesktopModules/MyAccount/Razor/";
        private static readonly Regex Markers = new Regex("<!--dnn-account:(navigation|title|summary|photo|(?:(?:body-)?(?:account|profile|security|communications)))-->", RegexOptions.CultureInvariant);

        /// <summary>Gets the virtual directory for this site's published views.</summary>
        /// <param name="portalId">ID of the site that owns the template.</param>
        /// <returns>The portal-specific virtual directory.</returns>
        internal static string PortalDirectory(int portalId) => DirectoryPath + portalId.ToString(CultureInfo.InvariantCulture) + "/";

        /// <summary>Builds a section anchor unique to its module placement.</summary>
        /// <param name="placementId">Tab module ID used to distinguish placements of the same module.</param>
        /// <param name="name">Section name used by the layout.</param>
        /// <returns>The HTML ID used by both navigation and the panel.</returns>
        internal static string SectionId(int placementId, string name) => "my-account-" + placementId.ToString(CultureInfo.InvariantCulture) + "-" + name;

        /// <summary>Checks whether a layout name can be used as a single file name.</summary>
        /// <param name="name">Layout name without a path or extension.</param>
        /// <returns>Whether the name is valid for a published Razor file.</returns>
        internal static bool ValidName(string name) => name != null && Regex.IsMatch(name, @"\A[\p{L}\p{Nd}][\p{L}\p{Nd} _-]{0,59}\z");

        /// <summary>Resolves a published layout within its portal's Razor directory.</summary>
        /// <param name="portalId">ID of the site that owns the template.</param>
        /// <param name="name">Layout name without a path or extension.</param>
        /// <returns>The application-relative view path.</returns>
        internal static string ViewPath(int portalId, string name)
        {
            if (!ValidName(name))
            {
                throw new FormatException("Invalid Razor layout name.");
            }

            return PortalDirectory(portalId) + "_Layout-" + name + ".cshtml";
        }

        /// <summary>Lists the Razor layouts available for selection on this site.</summary>
        /// <param name="portalId">ID of the site that owns the template.</param>
        /// <returns>Selectable layout names in display order.</returns>
        internal static IEnumerable<string> PublishedNames(int portalId)
        {
            var directory = HostingEnvironment.MapPath(PortalDirectory(portalId));
            return Directory.Exists(directory)
                ? Directory.GetFiles(directory, "_Layout-*.cshtml").Select(path => Path.GetFileNameWithoutExtension(path).Substring("_Layout-".Length))
                    .Where(ValidName).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                : Enumerable.Empty<string>();
        }

        /// <summary>Executes the Razor view with the enabled sections for this placement.</summary>
        /// <param name="virtualPath">Application-relative path to the Razor view.</param>
        /// <param name="portalId">ID of the site that owns the template.</param>
        /// <param name="placementId">Tab module ID used to distinguish placements of the same module.</param>
        /// <param name="enabled">Section names enabled in the placement settings.</param>
        /// <param name="presentation">Configured section display mode.</param>
        /// <returns>The rendered layout with its control markers preserved.</returns>
        internal static AccountLayout Render(string virtualPath, int portalId, int placementId, string[] enabled, string presentation)
        {
            var context = HttpContext.Current;
            var key = "MyAccount.Razor:" + virtualPath + ":" + placementId + ":" + presentation + ":" + string.Join(",", enabled);

            // Navigation and the module share this request, but carry their own copy of AccountLayout.
            if (context.Items[key] is string rendered)
            {
                return new AccountLayout(rendered, Markers);
            }

            IDictionary<string, object> model = new ExpandoObject();
            model["Sections"] = Array.AsReadOnly(enabled);
            model["ShowNavigation"] = enabled.Length > 1 && presentation != "accordion";
            model["Presentation"] = enabled.Length == 1 ? "single" : presentation == "accordion" ? "accordion" : "tabs";
            model["PortalId"] = portalId;
            model["TabModuleId"] = placementId;
            model["SectionId"] = new Func<string, string>(name => SectionId(placementId, name));
            model["Label"] = new Func<string, string>(name => Localization.GetString(name, AccountLayout.Resources));
            model["Section"] = new Func<string, IHtmlString>(name => SectionMarker(enabled, name, string.Empty));
            model["SectionBody"] = new Func<string, IHtmlString>(name => SectionMarker(enabled, name, AccountLayout.BodyPrefix));
            foreach (var name in new[] { "Navigation", "Title", "Summary", "Photo" })
            {
                model[name] = new Func<IHtmlString>(() => Marker(name.ToLowerInvariant()));
            }

            var page = WebPageBase.CreateInstanceFromVirtualPath(virtualPath);
            page.Context = new HttpContextWrapper(context);
            page.VirtualPath = virtualPath;
            var viewContext = new WebPageContext(page.Context, page, model);
            using (var output = new StringWriter(CultureInfo.CurrentCulture))
            {
                page.ExecutePageHierarchy(viewContext, output);
                var html = output.ToString();
                var result = new AccountLayout(html, Markers);
                context.Items[key] = html;
                return result;
            }
        }

        private static IHtmlString SectionMarker(string[] enabled, string name, string prefix)
        {
            if (!AccountLayout.Sections.Contains(name))
            {
                throw new FormatException("Unknown account section.");
            }

            return enabled.Contains(name) ? Marker(prefix + name) : new HtmlString(string.Empty);
        }

        private static IHtmlString Marker(string name) => new HtmlString("<!--dnn-account:" + name + "-->");
    }
}
