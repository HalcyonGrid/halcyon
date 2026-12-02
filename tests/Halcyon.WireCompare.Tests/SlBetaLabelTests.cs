using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The label <c>sl-beta</c> (Second Life's beta grid, <c>aditi</c>) is Second Life for every attended-only rule: never unattended, never logged in by the tool, never an unattended label, and the grid-label file cannot make it anything else.
    /// No existing rule is weakened: the lexical lock reads it as Second Life by itself.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class SlBetaLabelTests
    {
        [TestCase("sl-beta")]
        [TestCase("SL-BETA")]
        [TestCase("ｓｌ－ｂｅｔａ")]
        [TestCase("sl_beta")]
        [TestCase("slbeta")]
        public void Every_spelling_of_the_beta_label_reads_as_second_life(string label)
        {
            Assert.That(GridGuard.IsSecondLife(label), Is.True);
        }

        [Test]
        public void The_label_file_the_owners_how_to_gives_has_no_problem_and_maps_the_three_ids()
        {
            GridLabels labels = GridLabels.Parse("agni = sl\naditi = sl-beta\nhalcyontest = halcyon\n", out List<string> problems);
            Assert.That(problems, Is.Empty);
            Assert.That(new[] { labels.LabelOf("agni"), labels.LabelOf("aditi"), labels.LabelOf("halcyontest") }, Is.EqualTo(new[] { "sl", "sl-beta", "halcyon" }));
            Assert.That(labels.GridIdOf("halcyon"), Is.EqualTo("halcyontest"));
        }

        [Test]
        public void The_beta_grids_id_is_the_label_sl_beta_without_a_line_and_agni_is_still_sl()
        {
            GridLabels labels = GridLabels.Parse(string.Empty, out List<string> problems);
            Assert.That(problems, Is.Empty);
            Assert.That(labels.LabelOf("aditi"), Is.EqualTo("sl-beta"));
            Assert.That(labels.LabelOf("agni"), Is.EqualTo("sl"));
            Assert.That(GridLabels.SecondLifeBeta, Is.EqualTo("sl-beta"));
        }

        [Test]
        public void A_line_may_name_a_second_life_id_only_with_its_own_label_sl_for_the_main_grid_and_sl_beta_for_the_beta_grid()
        {
            GridLabels labels = GridLabels.Parse("aditi = sl-beta\nagni = sl\nutil.aditi.lindenlab.com = sl-beta\nutil.agni.lindenlab.com = halcyon\nsecondlife = other\nagni = sl-beta\n", out List<string> problems);
            Assert.That(labels.LabelOf("aditi"), Is.EqualTo("sl-beta"));
            Assert.That(labels.LabelOf("util.aditi.lindenlab.com"), Is.EqualTo("sl-beta"));
            Assert.That(labels.LabelOf("util.agni.lindenlab.com"), Is.EqualTo("other"), "a line that makes a Second Life id a Halcyon grid is ignored");
            Assert.That(labels.LabelOf("secondlife"), Is.EqualTo("other"));
            Assert.That(problems.Count(p => p.Contains("names Second Life's grid as another label")), Is.EqualTo(3));
            Assert.That(labels.LabelOf("agni"), Is.EqualTo("sl"), "the main grid is never remapped to the beta label either");
            Assert.That(GridLabels.Parse("aditi = sl\n", out _).LabelOf("aditi"), Is.EqualTo("sl-beta"));
            Assert.That(GridLabels.Parse("aditi = halcyon\n", out List<string> p2).LabelOf("aditi"), Is.EqualTo("sl-beta"), "the built-in label stands over a line that is ignored");
            Assert.That(p2, Has.Count.EqualTo(1));
        }

        [Test]
        public void The_beta_grid_is_never_offered_to_start_a_viewer_on_and_is_never_an_unattended_label()
        {
            GridLabels labels = GridLabels.Parse("aditi = sl-beta\n", out _);
            Assert.That(labels.GridIdOf("sl-beta"), Is.Null);
            Assert.That(GridGuard.RefuseLabel("sl-beta"), Is.Not.Null);
            Assert.That(GridGuard.RefuseLabel("sl-beta", labels), Is.Not.Null);
            Assert.That(GridGuard.RefuseReported("sl-beta", "aditi", "sl-beta"), Is.Not.Null);
            Assert.That(GridGuard.RefuseReported("halcyon", "aditi", "sl-beta"), Is.Not.Null);
            Assert.That(GridGuard.RefuseReported("halcyon", "halcyontest", "sl-beta"), Is.Not.Null);
            Assert.That(GridGuard.RefuseViewerGrid("sl-beta", "aditi", labels), Is.Not.Null);
            Assert.That(GridGuard.IsHalcyonLabel("sl-beta"), Is.False);
        }

        [TestCase(true, "Viewer", "aditi", "sl-beta", true)]
        [TestCase(true, "Trigger", "aditi", "sl-beta", false)]
        [TestCase(false, "Viewer", "aditi", "sl-beta", false)]
        [TestCase(false, "Trigger", "aditi", "sl-beta", false)]
        [TestCase(false, "Viewer", "halcyontest", "sl-beta", false)]
        [TestCase(true, "Trigger", "util.aditi.lindenlab.com", "sl-beta", false)]
        public void A_check_on_the_beta_grid_follows_the_second_life_rule(bool attended, string source, string gridId, string label, bool allowed)
        {
            string refusal = DriverSession.CheckRefusal(attended, "halcyon", false, source == "Trigger" ? CommandSource.Trigger : CommandSource.Viewer, gridId, label);
            Assert.That(refusal == null, Is.EqualTo(allowed), refusal);
        }

        [Test]
        public void An_unattended_driver_for_the_beta_label_is_refused_before_it_reads_a_byte()
        {
            MemoryPipe silence = new MemoryPipe();
            silence.Writer.Dispose();
            StringWriter log = new StringWriter();
            Assert.That(LeapCommands.Drive(new[] { "--unattended", "--grid", "sl-beta", "--scenario", "idle-60" }, silence.Reader, new MemoryStream(), log), Is.EqualTo(Driver.Refused));
            Assert.That(log.ToString(), Does.Contain("never log in to Second Life"));
        }

        [Test]
        public void The_orchestrator_refuses_an_unattended_check_and_accepts_the_beta_label_for_an_attended_one()
        {
            using LslCheckKit kit = new LslCheckKit();
            StringWriter error = new StringWriter();
            Assert.That(LslCheckCommand.Execute(new[] { "new", "--grid", "sl-beta", "--unattended", "--checks-dir", kit.Checks }, new StringWriter(), error, kit.Deps()), Is.EqualTo(3));
            Assert.That(LslCheckCommand.Execute(new[] { "08-lsl-json", "--grid", "sl-beta", "--bundle-only", "--checks-dir", kit.Checks, "--results-dir", kit.Results, "--dir", kit.Driver }, new StringWriter(), error, kit.Deps()), Is.Zero);
        }
    }
}
