// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information

namespace DotNetNuke.Modules.MyAccount
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Web;
    using System.Web.Helpers;
    using System.Web.UI.WebControls;

    using DotNetNuke.Entities.Modules;
    using DotNetNuke.Entities.Profile;
    using DotNetNuke.Entities.Tabs;
    using DotNetNuke.Entities.Users;
    using DotNetNuke.Framework;
    using DotNetNuke.Security.Permissions;
    using DotNetNuke.Services.Localization;

    /// <summary>Configures the sections, profile groups and layout for one module placement.</summary>
    public partial class AccountSettings : ModuleSettingsBase
    {
        private static readonly object PublishLock = new object();
        private string standardMarkup;
        private string stagedView;
        private string publishName;
        private bool? valid;

        /// <summary>Gets the Razor starter corresponding to the site's standard layout.</summary>
        protected string StandardRazor
        {
            get
            {
                var files = AccountLayout.Files(this.Server.MapPath("~/DesktopModules/MyAccount"), this.PortalSettings.HomeDirectoryMapPath);
                var bundled = this.Server.MapPath("~/DesktopModules/MyAccount/Templates/Default.html");
                return string.Equals(files[AccountLayout.DefaultName], bundled, StringComparison.OrdinalIgnoreCase)
                    ? File.ReadAllText(this.Server.MapPath(AccountRazor.DirectoryPath + "_Standard.cshtml"))
                    : new AccountLayout(this.StandardMarkup).ToRazor();
            }
        }

        /// <summary>Gets the standard slot markup for this portal.</summary>
        protected string StandardMarkup => this.standardMarkup ??= AccountLayout.Read(
            AccountLayout.DefaultName,
            null,
            this.Server.MapPath("~/DesktopModules/MyAccount"),
            this.PortalSettings.HomeDirectoryMapPath,
            this.PortalId,
            this.TabModuleId,
            AccountLayout.Sections,
            "tabs").Markup;

        /// <summary>Gets the placement-specific form name shared by the profile group checkboxes.</summary>
        protected string ShownGroupName => this.UniqueID + "$ShownGroup";

        private bool CanSetPrimaryPlacement => this.PortalSettings.ActiveTab is TabInfo tab
            && tab.TabID == this.TabId && tab.PortalID == this.PortalId && TabPermissionController.CanManagePage(tab);

        /// <inheritdoc />
        public override void LoadSettings()
        {
            if (this.IsPostBack)
            {
                return;
            }

            this.LoadPrimaryPlacement();
            var modulePath = this.Server.MapPath("~/DesktopModules/MyAccount");
            var files = AccountLayout.Files(modulePath, this.PortalSettings.HomeDirectoryMapPath);
            var enabled = ((string)this.TabModuleSettings["AccountSections"] ?? string.Join(",", AccountLayout.Sections)).Split(',');
            foreach (var name in AccountLayout.Sections)
            {
                this.SectionList.Items.Add(new ListItem(Localization.GetString(name, AccountLayout.Resources), name) { Selected = enabled.Contains(name) });
            }

            this.Presentation.Items.Add(new ListItem(this.LocalizeText("Tabs"), "tabs"));
            this.Presentation.Items.Add(new ListItem(this.LocalizeText("Accordion"), "accordion"));
            this.Presentation.SelectedValue = (string)this.TabModuleSettings["AccountPresentation"] == "accordion" ? "accordion" : "tabs";

            foreach (var name in files.Keys)
            {
                var label = string.Equals(name, AccountLayout.DefaultName, StringComparison.OrdinalIgnoreCase) ? this.LocalizeText("StandardLayout") : name;
                this.Layouts.Items.Add(new ListItem(label, name));
            }

            foreach (var name in AccountRazor.PublishedNames(this.PortalId))
            {
                this.Layouts.Items.Add(new ListItem(name + " (.cshtml)", AccountRazor.Prefix + name));
                if (this.UserInfo.IsSuperUser)
                {
                    this.ViewState[AccountRazor.Prefix + name] = Fingerprint(this.ReadPublished(name));
                }
            }

            if (this.UserInfo.IsSuperUser)
            {
                this.Layouts.Items.Add(new ListItem(this.LocalizeText("NewRazor"), AccountRazor.NewLayout));
            }

            if (!string.IsNullOrWhiteSpace((string)this.TabModuleSettings["CustomLayout"]) || (string)this.TabModuleSettings["AccountLayout"] == AccountLayout.CustomName)
            {
                this.Layouts.Items.Add(new ListItem(this.LocalizeText("LegacyLayout"), AccountLayout.CustomName));
            }

            var selected = (string)this.TabModuleSettings["AccountLayout"] ?? AccountLayout.DefaultName;
            this.Layouts.SelectedValue = this.Layouts.Items.FindByValue(selected) == null ? AccountLayout.DefaultName : selected;
            if (this.UserInfo.IsSuperUser)
            {
                this.RazorSource.Text = selected.StartsWith(AccountRazor.Prefix, StringComparison.Ordinal) && this.Layouts.SelectedValue == selected
                    ? this.ReadPublished(selected.Substring(AccountRazor.Prefix.Length)) : this.StandardRazor;
            }

            var custom = (string)this.TabModuleSettings["CustomLayout"];
            this.Custom.Text = string.IsNullOrWhiteSpace(custom) ? this.StandardMarkup : custom;
        }

        /// <inheritdoc />
        public override void UpdateSettings()
        {
            if (!this.HasValidLayout())
            {
                return;
            }

            var choice = this.Layouts.SelectedValue;
            if (this.stagedView != null)
            {
                this.Publish();
                choice = AccountRazor.Prefix + this.publishName;
            }

            var modules = ModuleController.Instance;
            modules.UpdateTabModuleSetting(this.TabModuleId, "AccountSections", string.Join(",", this.SelectedSections()));
            modules.UpdateTabModuleSetting(this.TabModuleId, "AccountPresentation", this.Presentation.SelectedValue);
            modules.UpdateTabModuleSetting(this.TabModuleId, "AccountLayout", choice);
            if (this.Layouts.SelectedValue == AccountLayout.CustomName)
            {
                modules.UpdateTabModuleSetting(this.TabModuleId, "CustomLayout", this.Custom.Text);
            }

            if (!string.IsNullOrEmpty(this.GroupOrder.Value))
            {
                var groups = this.GetSiteGroups();
                var ordered = AccountEditor.OrderedGroups(groups, HttpUtility.UrlDecode(this.GroupOrder.Value)).ToArray();
                var value = ordered.SequenceEqual(groups) ? string.Empty : string.Join("\n", ordered);
                modules.UpdateTabModuleSetting(this.TabModuleId, "ProfileGroupOrder", value);
            }

            var previous = AccountEditor.HiddenGroups((string)this.TabModuleSettings["HiddenProfileGroups"]);
            var hidden = this.GetHiddenGroups(previous);
            if (!hidden.SetEquals(previous))
            {
                var value = string.Join("\n", this.GetSiteGroups().Where(hidden.Contains));
                modules.UpdateTabModuleSetting(this.TabModuleId, "HiddenProfileGroups", value);
            }

            this.SavePrimaryPlacement();
        }

        /// <inheritdoc />
        protected override void OnInit(EventArgs e)
        {
            base.OnInit(e);
            this.HostEditor.Visible = this.UserInfo.IsSuperUser;
            if (this.UserInfo.IsSuperUser)
            {
                ServicesFramework.Instance.RequestAjaxAntiForgerySupport();
            }

            this.ValidLayout.Text = this.LocalizeText("Validation");
            this.ValidLayout.ServerValidate += (sender, args) => args.IsValid = this.HasValidLayout();
        }

        /// <inheritdoc />
        protected override void OnPreRender(EventArgs e)
        {
            base.OnPreRender(e);
            if (this.UserInfo.IsSuperUser)
            {
                foreach (ListItem item in this.Layouts.Items)
                {
                    if (item.Value.StartsWith(AccountRazor.Prefix, StringComparison.Ordinal))
                    {
                        var name = item.Value.Substring(AccountRazor.Prefix.Length);
                        var path = this.Server.MapPath(AccountRazor.ViewPath(this.PortalId, name));
                        if (File.Exists(path))
                        {
                            item.Attributes["data-source"] = File.ReadAllText(path);
                        }
                    }
                }
            }

            var groups = this.GetSiteGroups();
            var preferred = string.IsNullOrEmpty(this.GroupOrder.Value)
                ? (string)this.TabModuleSettings["ProfileGroupOrder"] : HttpUtility.UrlDecode(this.GroupOrder.Value);
            var saved = AccountEditor.HiddenGroups((string)this.TabModuleSettings["HiddenProfileGroups"]);
            var hidden = this.GetHiddenGroups(saved);
            this.ViewState["ShownProfileGroups"] = groups.Except(saved).ToArray();
            this.GroupControls.Visible = groups.Count > 0;
            this.NoGroups.Visible = groups.Count == 0;
            this.GroupList.DataSource = AccountEditor.OrderedGroups(groups, preferred).Select(name =>
            {
                var label = Localization.GetString("ProfileProperties_" + name + ".Header", AccountEditor.ProfileResources);
                return new { Name = name, Label = string.IsNullOrEmpty(label) ? name : label, SiteIndex = groups.IndexOf(name), Shown = !hidden.Contains(name) };
            });
            this.GroupList.DataBind();
        }

        private static string Fingerprint(string source)
        {
            using (var hash = SHA256.Create())
            {
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(source.Replace("\r\n", "\n"))));
            }
        }

        private string ReadPublished(string name) => File.ReadAllText(this.Server.MapPath(AccountRazor.ViewPath(this.PortalId, name)));

        private void LoadPrimaryPlacement()
        {
            if (!this.CanSetPrimaryPlacement)
            {
                return;
            }

            var placements = AccountPlacements.InPreferenceOrder(ModuleController.Instance.GetTabModules(this.TabId).Values, null).ToList();
            if (placements.Count < 2)
            {
                return;
            }

            this.PrimaryPlacementPanel.Visible = true;
            this.PrimaryPlacement.Items.Add(new ListItem(this.LocalizeText("PrimaryAutomatic"), string.Empty));
            foreach (var placement in placements)
            {
                var format = this.LocalizeText(placement.TabModuleID == this.TabModuleId ? "CurrentPlacementOption" : "PlacementOption");
                var text = string.Format(CultureInfo.CurrentCulture, format, placement.ModuleTitle, placement.PaneName, placement.TabModuleID);
                this.PrimaryPlacement.Items.Add(new ListItem(text, placement.TabModuleID.ToString(CultureInfo.InvariantCulture)));
            }

            var primary = TabController.Instance.GetTabSettings(this.TabId)[AccountPlacements.PrimarySetting] as string;
            this.PrimaryPlacement.SelectedValue = this.PrimaryPlacement.Items.FindByValue(primary) == null ? string.Empty : primary;
            this.ViewState[AccountPlacements.PrimarySetting] = this.PrimaryPlacement.SelectedValue;
        }

        private void SavePrimaryPlacement()
        {
            var selected = this.PrimaryPlacement.SelectedValue;
            if (this.ViewState[AccountPlacements.PrimarySetting] is not string original || selected == original || !this.CanSetPrimaryPlacement)
            {
                return;
            }

            if (string.IsNullOrEmpty(selected))
            {
                TabController.Instance.DeleteTabSetting(this.TabId, AccountPlacements.PrimarySetting);
            }
            else if (int.TryParse(selected, out var selectedId)
                && AccountPlacements.InPreferenceOrder(ModuleController.Instance.GetTabModules(this.TabId).Values, null).Any(m => m.TabModuleID == selectedId))
            {
                TabController.Instance.UpdateTabSetting(this.TabId, AccountPlacements.PrimarySetting, selected);
            }
        }

        private string PrepareRazor(string choice)
        {
            var create = choice == AccountRazor.NewLayout;
            if (create && !this.UserInfo.IsSuperUser)
            {
                throw new UnauthorizedAccessException();
            }

            var name = create ? this.RazorName.Text.Trim() : choice.Substring(AccountRazor.Prefix.Length);
            if (!AccountRazor.ValidName(name))
            {
                throw new FormatException(this.LocalizeText("RazorNameError"));
            }

            var target = AccountRazor.ViewPath(this.PortalId, name);
            if (!this.UserInfo.IsSuperUser)
            {
                return target;
            }

            var original = (string)this.ViewState[AccountRazor.Prefix + name];
            if (!create && Fingerprint(this.RazorSource.Text) == original)
            {
                return target;
            }

            AntiForgery.Validate();
            this.publishName = name;
            this.CheckVersion(create);
            var directory = AccountRazor.PortalDirectory(this.PortalId);
            Directory.CreateDirectory(this.Server.MapPath(directory));
            this.stagedView = directory + "_Draft-" + Guid.NewGuid().ToString("N") + ".cshtml";
            var physical = this.Server.MapPath(this.stagedView);
            this.Context.AddOnRequestCompleted(context => File.Delete(physical));
            File.WriteAllText(physical, this.RazorSource.Text);
            return this.stagedView;
        }

        private void CheckVersion(bool create)
        {
            var target = this.Server.MapPath(AccountRazor.ViewPath(this.PortalId, this.publishName));
            if (create)
            {
                if (File.Exists(target))
                {
                    throw new InvalidOperationException(this.LocalizeText("RazorNameTaken"));
                }

                return;
            }

            if (!File.Exists(target) || Fingerprint(File.ReadAllText(target)) != (string)this.ViewState[AccountRazor.Prefix + this.publishName])
            {
                throw new InvalidOperationException(this.LocalizeText("RazorChanged"));
            }
        }

        private void Publish()
        {
            if (!this.UserInfo.IsSuperUser)
            {
                throw new UnauthorizedAccessException();
            }

            var target = this.Server.MapPath(AccountRazor.ViewPath(this.PortalId, this.publishName));
            var source = this.Server.MapPath(this.stagedView);
            lock (PublishLock)
            {
                var create = this.Layouts.SelectedValue == AccountRazor.NewLayout;
                this.CheckVersion(create);
                if (create)
                {
                    File.Move(source, target);
                }
                else
                {
                    File.Replace(source, target, null);
                }
            }
        }

        private HashSet<string> GetHiddenGroups(HashSet<string> saved)
        {
            var hidden = new HashSet<string>(saved, StringComparer.Ordinal);
            var posted = this.Request.Form.GetValues(this.ShownGroupName);
            if (posted != null && this.ViewState["ShownProfileGroups"] is string[] original)
            {
                var shown = posted.Where(value => value.Length > 0).Select(value => HttpUtility.UrlDecode(value)).ToArray();
                hidden.UnionWith(original.Except(shown));
                hidden.ExceptWith(shown.Except(original));
            }

            return hidden;
        }

        private List<string> GetSiteGroups()
        {
            var profile = new UserProfile();
            profile.InitialiseProfile(this.PortalId, false);
            return profile.ProfileProperties.Cast<ProfilePropertyDefinition>().Select(p => p.PropertyCategory)
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToList();
        }

        private IEnumerable<string> SelectedSections()
        {
            return this.SectionList.Items.Cast<ListItem>().Where(i => i.Selected).Select(i => i.Value);
        }

        private bool HasValidLayout()
        {
            if (this.valid.HasValue)
            {
                return this.valid.Value;
            }

            var choice = this.Layouts.SelectedValue;
            try
            {
                var sections = this.SelectedSections().ToArray();
                var isRazor = choice == AccountRazor.NewLayout || choice.StartsWith(AccountRazor.Prefix, StringComparison.Ordinal);
                if (sections.Length == 0)
                {
                    this.valid = false;
                }
                else if (isRazor)
                {
                    var path = this.PrepareRazor(choice);
                    AccountRazor.Render(path, this.PortalId, this.TabModuleId, sections, this.Presentation.SelectedValue);
                    this.valid = true;
                }
                else
                {
                    var files = AccountLayout.Files(this.Server.MapPath("~/DesktopModules/MyAccount"), this.PortalSettings.HomeDirectoryMapPath);
                    var layout = choice == AccountLayout.CustomName ? new AccountLayout(this.Custom.Text) : AccountLayout.FromFile(files[choice]);
                    this.valid = layout.SectionOrder.Intersect(sections).Any();
                }
            }
            catch (Exception ex)
            {
                this.valid = false;
                if (this.UserInfo.IsSuperUser && (choice == AccountRazor.NewLayout || choice.StartsWith(AccountRazor.Prefix, StringComparison.Ordinal)))
                {
                    var detail = ex.Message;
                    if (ex is HttpCompileException compile && compile.Results?.Errors.Count > 0)
                    {
                        var error = compile.Results.Errors[0];
                        detail = string.Format(this.LocalizeText("RazorLineError"), error.Line, error.ErrorText);
                    }
                    else if (ex is HttpParseException parse && parse.Line > 0)
                    {
                        detail = string.Format(this.LocalizeText("RazorLineError"), parse.Line, parse.Message);
                    }
                    else if (!(ex is FormatException || ex is InvalidOperationException))
                    {
                        DotNetNuke.Services.Exceptions.Exceptions.LogException(ex);
                    }

                    this.ValidLayout.Text = HttpUtility.HtmlEncode(string.Format(this.LocalizeText("RazorError"), detail));
                }
            }

            return this.valid.Value;
        }
    }
}
