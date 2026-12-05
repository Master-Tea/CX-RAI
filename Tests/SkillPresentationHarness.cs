using System;
using System.Collections.Generic;
using System.Linq;
using CX_RAI.Services;

namespace CX_RAI.Services
{
    public sealed class SkillDescriptor
    {
        public string Key { get; set; }
        public string DisplayName { get; set; }
        public string Glyph { get; set; }
        public string Description { get; set; }
        public bool IsEnabled { get; set; }
    }
}

public static class SkillPresentationHarness
{
    private static int assertions;

    private static SkillDescriptor Skill(string key, string label, bool enabled = true)
    {
        return new SkillDescriptor { Key = key, DisplayName = label, Glyph = "doc", Description = "Description", IsEnabled = enabled };
    }

    private static void Check(bool success, string message)
    {
        assertions++;
        if (!success) throw new InvalidOperationException(message);
    }

    public static void Main()
    {
        var first = Skill("documents", "Documents");
        var second = Skill("slides", "Slides");
        var skills = new[] { first, second };
        string original = SkillPresentationPolicy.MenuSignature(skills);
        Check(original == SkillPresentationPolicy.MenuSignature(skills), "Unchanged menu signature");
        first.DisplayName = "Renamed";
        Check(original != SkillPresentationPolicy.MenuSignature(skills), "Rename must invalidate menu");
        first.DisplayName = "Documents";
        first.Glyph = "new-icon";
        Check(original != SkillPresentationPolicy.MenuSignature(skills), "Icon must invalidate menu");
        first.Glyph = "doc";
        first.Description = "Updated description";
        Check(original != SkillPresentationPolicy.MenuSignature(skills), "Description must invalidate menu");
        first.Description = "Description";
        Check(original != SkillPresentationPolicy.MenuSignature(skills.Reverse()), "Reorder must invalidate menu");
        second.IsEnabled = false;
        Check(SkillPresentationPolicy.MenuSignature(skills) == SkillPresentationPolicy.MenuSignature(new[] { first }), "Disabled skills must be absent");
        Check(SkillPresentationPolicy.MenuSignature(null) == string.Empty, "Null menu");
        Check(SkillPresentationPolicy.MenuSignature(new SkillDescriptor[] { null }) == string.Empty, "Null descriptor");
        Check(SkillPresentationPolicy.MenuSignature(new[] { Skill("a:b", "c") }) != SkillPresentationPolicy.MenuSignature(new[] { Skill("a", "b:c") }), "Field separators cannot collide");

        second.IsEnabled = true;
        IList<string> selected = SkillPresentationPolicy.EnabledSelection(new[] { "slides", "missing", "DOCUMENTS", "documents", null }, skills);
        Check(selected.SequenceEqual(new[] { "slides", "DOCUMENTS" }), "Keep enabled order and deduplicate case-insensitively");
        second.IsEnabled = false;
        Check(SkillPresentationPolicy.EnabledSelection(new[] { "slides", "documents" }, skills).SequenceEqual(new[] { "documents" }), "Drop disabled selection");
        Check(SkillPresentationPolicy.EnabledSelection(new[] { "slides" }, new[] { first }).Count == 0, "Drop deleted selection");
        Check(SkillPresentationPolicy.EnabledSelection(null, skills).Count == 0, "Null selection");
        Check(SkillPresentationPolicy.EnabledSelection(new[] { "documents" }, null).Count == 0, "Absent catalog");
        Check(SkillPresentationPolicy.EnabledSelection(new[] { "documents" }, new[] { first, first, null }).Count == 1, "Duplicate descriptors");
        Console.WriteLine("PASS: skill presentation policy, " + assertions + " executable assertions");
    }
}
