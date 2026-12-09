// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information

namespace DotNetNuke.Modules.MyAccount
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Text.RegularExpressions;
    using System.Web.UI;
    using System.Xml;
    using System.Xml.Linq;

    /// <summary>Binds validated layout slots to live Web Forms controls.</summary>
    internal sealed class AccountLayout
    {
        /// <summary>Resource file for section labels and member-facing messages.</summary>
        internal const string Resources = "~/DesktopModules/MyAccount/App_LocalResources/View.ascx.resx";

        /// <summary>Identifies sections whose outer markup is supplied by the Razor view.</summary>
        internal const string BodyPrefix = "body-";

        /// <summary>File name of the standard slot layout.</summary>
        internal const string DefaultName = "Default.html";

        /// <summary>Settings list value for slot markup saved with the placement.</summary>
        internal const string CustomName = "(custom)";

        /// <summary>Supported section names in their default display order.</summary>
        internal static readonly string[] Sections = { "account", "profile", "security", "communications" };
        private const int MaxMarkupLength = 16000;
        private static readonly string[] Wrappers = { "div", "aside", "section", "header", "footer" };
        private readonly XElement root;
        private readonly string[] fragments;
        private readonly string[] slots;

        /// <summary>Initializes a new instance of the <see cref="AccountLayout"/> class from slot markup.</summary>
        /// <param name="markup">XML containing wrapper elements and named slots.</param>
        internal AccountLayout(string markup)
        {
            using (var reader = XmlReader.Create(new StringReader(markup), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = MaxMarkupLength,
                XmlResolver = null,
            }))
            {
                this.root = XElement.Load(reader);
            }

            var slots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var node in this.root.DescendantsAndSelf())
            {
                if (node.Ancestors().Skip(32).Any())
                {
                    throw new FormatException("Layout wrappers are nested too deeply.");
                }

                if (node.Name == "slot")
                {
                    var name = (string)node.Attribute("name");
                    if (node.HasElements || node.Value.Trim().Length != 0 || node.Attributes().Count() != 1
                        || !(Sections.Contains(name) || name == "title" || name == "photo" || name == "summary" || name == "navigation")
                        || !slots.Add(name))
                    {
                        throw new FormatException("Invalid or repeated layout slot.");
                    }
                }
                else if (node.Name.Namespace != XNamespace.None || !Wrappers.Contains(node.Name.LocalName)
                    || node.Attributes().Any(a => a.Name != "class")
                    || node.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)))
                {
                    throw new FormatException("Unsupported layout element or attribute.");
                }
            }

            if (!Sections.Any(slots.Contains))
            {
                throw new FormatException("A layout must include an account section.");
            }

            this.Markup = markup;
            this.slots = this.root.DescendantsAndSelf("slot").Select(s => (string)s.Attribute("name")).ToArray();
        }

        /// <summary>Initializes a new instance of the <see cref="AccountLayout"/> class from rendered Razor output.</summary>
        /// <param name="rendered">HTML emitted by the Razor view.</param>
        /// <param name="markers">Pattern matching the section and navigation markers.</param>
        internal AccountLayout(string rendered, Regex markers)
        {
            this.fragments = markers.Split(rendered);
            var names = this.fragments.Where((part, index) => index % 2 == 1).ToArray();
            this.HasTemplatePanels = names.Any(name => name.StartsWith(BodyPrefix, StringComparison.Ordinal));
            this.slots = names.Select(name => name.StartsWith(BodyPrefix, StringComparison.Ordinal) ? name.Substring(BodyPrefix.Length) : name).ToArray();
            if (!this.slots.Any(Sections.Contains) || this.slots.Distinct().Count() != this.slots.Length)
            {
                throw new FormatException("Render at least one enabled section and render each layout helper only once.");
            }
        }

        /// <summary>Gets the source of a slot layout.</summary>
        internal string Markup { get; }

        /// <summary>Gets a value indicating whether the layout supplies its own section panels.</summary>
        internal bool HasTemplatePanels { get; }

        /// <summary>Gets a value indicating whether the layout includes a navigation slot.</summary>
        internal bool HasNavigation => this.slots.Contains("navigation");

        /// <summary>Gets the section names in template order.</summary>
        internal IEnumerable<string> SectionOrder => this.slots.Where(Sections.Contains);

        /// <summary>Lists bundled and portal slot layouts, giving the portal copy precedence.</summary>
        /// <param name="modulePath">Physical module directory.</param>
        /// <param name="portalPath">Physical home directory of the current site.</param>
        /// <returns>Template paths keyed by file name.</returns>
        internal static SortedDictionary<string, string> Files(string modulePath, string portalPath)
        {
            var files = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var directory in new[] { Path.Combine(modulePath, "Templates"), Path.Combine(portalPath, "MyAccount", "Templates") })
            {
                if (Directory.Exists(directory))
                {
                    foreach (var path in Directory.EnumerateFiles(directory, "*.html", SearchOption.TopDirectoryOnly))
                    {
                        files[Path.GetFileName(path)] = path;
                    }
                }
            }

            return files;
        }

        /// <summary>Reads a size-limited slot layout from disk.</summary>
        /// <param name="path">Physical path to the slot template.</param>
        /// <returns>The validated slot layout.</returns>
        internal static AccountLayout FromFile(string path)
        {
            using (var reader = File.OpenText(path))
            {
                var buffer = new char[MaxMarkupLength + 1];
                var length = reader.ReadBlock(buffer, 0, buffer.Length);
                if (length > MaxMarkupLength)
                {
                    throw new FormatException("Layout markup is too long.");
                }

                return new AccountLayout(new string(buffer, 0, length));
            }
        }

        /// <summary>Resolves a placement layout and falls back to the bundled layout when necessary.</summary>
        /// <param name="choice">Layout identifier stored in the placement settings.</param>
        /// <param name="custom">Slot markup saved with this placement.</param>
        /// <param name="modulePath">Physical module directory.</param>
        /// <param name="portalPath">Physical home directory of the current site.</param>
        /// <param name="portalId">ID of the site that owns the template.</param>
        /// <param name="placementId">Tab module ID used to distinguish placements of the same module.</param>
        /// <param name="enabled">Section names enabled in the placement settings.</param>
        /// <param name="presentation">Configured section display mode.</param>
        /// <returns>The resolved account layout.</returns>
        internal static AccountLayout Read(
            string choice,
            string custom,
            string modulePath,
            string portalPath,
            int portalId,
            int placementId,
            string[] enabled,
            string presentation)
        {
            if (choice?.StartsWith(AccountRazor.Prefix, StringComparison.Ordinal) == true)
            {
                try
                {
                    var path = AccountRazor.ViewPath(portalId, choice.Substring(AccountRazor.Prefix.Length));
                    return AccountRazor.Render(path, portalId, placementId, enabled, presentation);
                }
                catch (Exception ex)
                {
                    DotNetNuke.Services.Exceptions.Exceptions.LogException(ex);
                    choice = DefaultName;
                }
            }

            try
            {
                if (choice == CustomName)
                {
                    return new AccountLayout(custom ?? string.Empty);
                }

                if (Files(modulePath, portalPath).TryGetValue(choice ?? DefaultName, out var path))
                {
                    return FromFile(path);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is XmlException || ex is FormatException)
            {
                DotNetNuke.Services.Exceptions.Exceptions.LogException(ex);
            }

            return FromFile(Path.Combine(modulePath, "Templates", DefaultName));
        }

        /// <summary>Converts a validated slot layout into an editable Razor starter.</summary>
        /// <returns>Razor source with control placeholders expressed as model helpers.</returns>
        internal string ToRazor()
        {
            using (var output = new StringWriter())
            using (var writer = new HtmlTextWriter(output))
            {
                // Capture only validated wrapper markup. Escape Razor transitions in site-defined CSS classes.
                RenderNode(this.root, writer, name => writer.Write("<!--dnn-account:" + name + "-->"));
                var source = output.ToString().Replace("@", "&#64;");
                foreach (var name in this.slots)
                {
                    var helper = Sections.Contains(name) ? "Section(\"" + name + "\")"
                        : char.ToUpperInvariant(name[0]) + name.Substring(1) + "()";
                    source = source.Replace("<!--dnn-account:" + name + "-->", Environment.NewLine + "@Model." + helper + Environment.NewLine);
                }

                return source;
            }
        }

        /// <summary>Writes the layout and delegates each slot to the control renderer.</summary>
        /// <param name="writer">Writer for the module response.</param>
        /// <param name="renderSlot">Callback that renders a named Web Forms control.</param>
        internal void Render(HtmlTextWriter writer, Action<string> renderSlot)
        {
            if (this.fragments != null)
            {
                for (int i = 0; i < this.fragments.Length; i++)
                {
                    if (i % 2 == 0)
                    {
                        writer.Write(this.fragments[i]);
                    }
                    else
                    {
                        renderSlot(this.fragments[i]);
                    }
                }

                return;
            }

            RenderNode(this.root, writer, renderSlot);
        }

        private static void RenderNode(XElement node, HtmlTextWriter writer, Action<string> renderSlot)
        {
            if (node.Name == "slot")
            {
                renderSlot((string)node.Attribute("name"));
                return;
            }

            var css = (string)node.Attribute("class");
            if (css != null)
            {
                writer.AddAttribute(HtmlTextWriterAttribute.Class, css, true);
            }

            writer.RenderBeginTag(node.Name.LocalName);
            foreach (var child in node.Elements())
            {
                RenderNode(child, writer, renderSlot);
            }

            writer.RenderEndTag();
        }
    }
}
