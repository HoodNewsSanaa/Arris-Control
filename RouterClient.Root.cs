namespace ArrisControl;

internal sealed partial class RouterClient
{
    /// <summary>
    /// Sends one of the two fixed RootAccess payloads (enable/disable the diagnostic
    /// root shell) through the WIFI_BH CHANNEL injection. The envelope is re-validated
    /// here and again by the transport, so no other command can leave the app.
    /// </summary>
    public async Task SendRootPayloadAsync(string payload, CancellationToken token = default)
    {
        var body = RootAccess.BuildBody(payload);
        RootAccess.ValidateRootBody(body);
        await ConnectAsync(token);
        await VerifyIdentityAsync(token);
        await wire.SendAsync("/setData", body, token);
    }
}
