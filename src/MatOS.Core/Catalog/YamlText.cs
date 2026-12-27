using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace MatOS.Core.Catalog;

/// <summary>
/// Reads a YAML text as nodes. The text may be anyone's (an entry of an app source, a stack changed in the engine), so whatever is wrong with it is a
/// <see cref="YamlException"/>: YamlDotNet refuses a text nested more than 100 deep with an <see cref="InvalidOperationException"/>, which no caller expects.
/// </summary>
public static class YamlText
{
    public static YamlStream Load(string yaml)
    {
        var stream = new YamlStream();
        try
        {
            using var reader = new StringReader(yaml);
            stream.Load(reader);
        }
        catch (InvalidOperationException ex)
        {
            throw new YamlException("The YAML is nested too deeply.", ex);
        }

        return stream;
    }
}
