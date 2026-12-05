namespace CXPet
{
    internal static class TeaAppearance
    {
        internal static bool IsKnown(string id) => id == "field" || id == "dumpling" || id == "pixel" || id == "summer" || id == "dragon";
        internal static string FromSaved(string id) => IsKnown(id) ? id : "field";
    }
}
