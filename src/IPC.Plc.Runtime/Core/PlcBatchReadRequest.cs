namespace IPC.Plc.Communication.Core
{
    public sealed class PlcBatchReadRequest
    {
        public PlcBatchReadRequest(string address, PlcDataType dataType, int elementCount, int elementOffset)
        {
            Address = address ?? string.Empty;
            DataType = dataType;
            ElementCount = elementCount;
            ElementOffset = elementOffset;
        }

        public string Address { get; private set; }
        public PlcDataType DataType { get; private set; }
        public int ElementCount { get; private set; }
        public int ElementOffset { get; private set; }
    }
}
