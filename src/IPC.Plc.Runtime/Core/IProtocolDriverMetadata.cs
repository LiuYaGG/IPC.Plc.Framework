using System.Collections.Generic;

namespace IPC.Plc.Communication.Core
{
    public interface IProtocolDriverMetadata
    {
        IList<PlcConnectionParameterDefinition> GetConnectionParameters();
        // Keys declare the supported tag types; values are example addresses for the editor.
        IReadOnlyDictionary<PlcDataType, string> GetTagAddressExamples();
    }
}
