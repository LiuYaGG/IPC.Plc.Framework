namespace IPC.Plc.Communication.Core
{
    /// <summary>允许客户端声明其支持的读写方式与限制。 Allows a client to describe its I/O capabilities and limits.</summary>
    public interface IPlcClientCapabilityProvider
    {
        /// <summary>获取此客户端的能力声明，包括批读、订阅与并发限制。 Gets the client's declared capabilities, including batch, subscription and concurrency limits.</summary>
        PlcClientCapabilities GetCapabilities();
    }
}
