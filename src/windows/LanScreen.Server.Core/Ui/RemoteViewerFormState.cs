using LanScreen.Server.Core.Viewer;

namespace LanScreen.Server.Core.Ui;

public sealed class RemoteViewerFormState
{
    public string Host { get; set; } = string.Empty;

    public string Port { get; set; } = "51900";

    public string PairCode { get; set; } = string.Empty;

    public RemoteConnectionValidation Validate() =>
        RemoteConnectionSettings.Validate(Host, Port, PairCode);
}
