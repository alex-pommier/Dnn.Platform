// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information

namespace DotNetNuke.Tests.Modules.MyAccount
{
    using System;
    using System.IO;
    using System.Linq;

    using DotNetNuke.Modules.MyAccount;
    using NUnit.Framework;

    [TestFixture]
    public class AccountLayoutTests
    {
        private const string ProfileSlot = "<slot name=\"profile\" />";

        [Test]
        public void ToRazor_PreservesSectionOrderAndEncodesClassNames()
        {
            var layout = new AccountLayout("<div class=\"team@work &amp; partners\">" + ProfileSlot + "<slot name=\"account\" /></div>");

            var source = layout.ToRazor();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(layout.SectionOrder, Is.EqualTo(new[] { "profile", "account" }));
                Assert.That(source, Does.Contain("team&#64;work &amp; partners"));
                Assert.That(source, Does.Contain("@Model.Section(\"profile\")"));
            }
        }

        [Test]
        public void DuplicateSectionIsRejected()
        {
            Assert.Throws<FormatException>(() => new AccountLayout("<section>" + ProfileSlot + ProfileSlot + "</section>"));
        }

        [TestCase(32, true)]
        [TestCase(33, false)]
        public void NestedWrappersRespectDepthLimit(int depth, bool accepted)
        {
            var markup = string.Concat(Enumerable.Repeat("<div>", depth)) + ProfileSlot + string.Concat(Enumerable.Repeat("</div>", depth));
            if (accepted)
            {
                Assert.That(new AccountLayout(markup).SectionOrder, Is.EqualTo(new[] { "profile" }));
            }
            else
            {
                Assert.Throws<FormatException>(() => new AccountLayout(markup));
            }
        }

        [TestCase(16000, true)]
        [TestCase(16001, false)]
        public void FileLayoutsRespectCharacterLimit(int length, bool accepted)
        {
            var file = Path.GetTempFileName();
            try
            {
                File.WriteAllText(file, ProfileSlot.PadRight(length));
                if (accepted)
                {
                    Assert.That(AccountLayout.FromFile(file).SectionOrder, Is.EqualTo(new[] { "profile" }));
                }
                else
                {
                    Assert.Throws<FormatException>(() => AccountLayout.FromFile(file));
                }
            }
            finally
            {
                File.Delete(file);
            }
        }
    }
}
