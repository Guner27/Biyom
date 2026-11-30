namespace Biyom.Bridge;

public static class ExtensionIdentity
{
    public const string Id = "jbeoilaocnlgefhakfbiomhgckdekhnl";
    public const string LegacyId = "ekjioljcknbhoadkkjegcnmladfhnnma";
    public const string FirefoxId = "biyom@guner27.github.io";
    public const string Origin = "chrome-extension://" + Id + "/";
    public const string LegacyOrigin = "chrome-extension://" + LegacyId + "/";

    public static bool Allows(string origin) => origin is Origin or LegacyOrigin;

    public static bool AllowsHostArguments(string[] arguments) =>
        arguments.Length > 0 && (Allows(arguments[0]) ||
            arguments is [string manifest, FirefoxId] &&
            System.IO.Path.IsPathFullyQualified(manifest) &&
            System.IO.Path.GetFileName(manifest) == "biyom-firefox-native-host.json");
}
