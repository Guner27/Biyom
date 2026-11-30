namespace Biyom.Bridge;

public static class ExtensionIdentity
{
    public const string Id = "jbeoilaocnlgefhakfbiomhgckdekhnl";
    public const string LegacyId = "ekjioljcknbhoadkkjegcnmladfhnnma";
    public const string Origin = "chrome-extension://" + Id + "/";
    public const string LegacyOrigin = "chrome-extension://" + LegacyId + "/";

    public static bool Allows(string origin) => origin is Origin or LegacyOrigin;
}
