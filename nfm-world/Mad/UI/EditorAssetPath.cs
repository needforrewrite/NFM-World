namespace NFMWorld.UI;

internal static class EditorAssetPath
{
    internal static bool IsValid(string path)
        => path.Split('/').All(part => !string.IsNullOrWhiteSpace(part)
                                       && !part.EndsWith('.')
                                       && !part.EndsWith(' ')
                                       && part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                                       && !part.Contains(':')
                                       && !part.Contains('\\')
        );
}
