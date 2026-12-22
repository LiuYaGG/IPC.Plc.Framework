using System.Collections.Generic;

namespace IPC.Plc.Communication.Core
{
    public interface IPlcBatchReadClient
    {
        IList<PlcBatchReadResult> ReadMany(IList<PlcBatchReadRequest> requests);
    }
}
