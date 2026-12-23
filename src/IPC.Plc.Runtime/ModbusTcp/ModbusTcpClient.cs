/*----------------------------------------------------------------
* 项目名称 ：IPC.Plc.Communication.ModbusTcp
* 项目描述 ：
* 类 名 称 ：ModbusTcpClient
* 类 描 述 ：
* 所在的域 ：
* 命名空间 ：IPC.Plc.Communication.ModbusTcp
* 机器名称 ：UNKNOWN 
* CLR 版本 ：10.0.0
* 作    者 ：ipc
* 创建时间 ：2026-06-23 17:52:06
* 更新时间 ：2026-06-23 17:52:06
* 版 本 号 ：v1.0.0.0
*******************************************************************
* Copyright @ ipc 2026. All rights reserved.
*******************************************************************
//----------------------------------------------------------------*/
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using IPC.Plc.Communication.Core;
using NModbus;
using IPC.Plc.Communication.ModbusUdp;

namespace IPC.Plc.Communication.ModbusTcp
{

    public class ModbusTcpClient : IHaGuardedWriteClient, IPlcClient, IPlcBatchReadClient, IAsyncPlcClient, IAsyncPlcBatchReadClient, IPlcStringWriter, IAsyncPlcBatchWriteClient
    {

        private readonly PlcConnectionOptions _options;
        private readonly ModbusDriverOptions _driverOptions;
        private readonly PlcProtocol _protocol;
        private UdpClient? _udpClient;
        private TcpClient? _tcpClient;
        private NetworkStream? _stream;
        private IModbusMasterAdapter? _adapter;

        public ModbusTcpClient(PlcConnectionOptions options)
            : this(options, PlcProtocol.ModbusTcp)
        {
        }

        protected ModbusTcpClient(PlcConnectionOptions options, PlcProtocol protocol)
        {
            if (options == null)
                throw new ArgumentNullException("options");
            _options = options;
            _protocol = protocol;
            _driverOptions = ModbusDriverOptions.ParseNetwork(options.DriverOptionsJson);
        }

        public bool IsConnected
        {
            get { return _adapter != null && (_protocol == PlcProtocol.ModbusUdp ? _udpClient?.Client?.Connected == true : _tcpClient?.Client?.Connected == true); }
        }

        public PlcProtocol Protocol
        {
            get { return _protocol; }
        }

        public void Connect()
        {
            using CancellationTokenSource timeout = new CancellationTokenSource(
                _options.TimeoutMilliseconds > 0 ? _options.TimeoutMilliseconds : 3000);
            ConnectAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
        }

        public async ValueTask ConnectAsync(CancellationToken cancellationToken)
        {
            Disconnect();
            cancellationToken.ThrowIfCancellationRequested();
            _ = GetUnitId(); // Reject invalid station numbers before contacting the endpoint.

            int port = _options.Port <= 0 ? 502 : _options.Port;
            if (_protocol == PlcProtocol.ModbusUdp)
            {
                var addresses = await Compat.GetHostAddressesAsync(_options.Host, cancellationToken).ConfigureAwait(false);
                var udp = new UdpClient(addresses[0].AddressFamily);
                try
                {
                    udp.Connect(new System.Net.IPEndPoint(addresses[0], port));
                    _udpClient = udp;
                    _adapter = new ModbusUdpMasterAdapter(udp, GetUnitId(), _options.TimeoutMilliseconds, _driverOptions);
                }
                catch { udp.Dispose(); _udpClient = null; _adapter = null; throw; }
                return;
            }
            TcpClient client = new TcpClient();
            try
            {
                client.ReceiveTimeout = _options.TimeoutMilliseconds;
                client.SendTimeout = _options.TimeoutMilliseconds;
                await client.ConnectAsync(_options.Host, port, cancellationToken).ConfigureAwait(false);
                NetworkStream stream = client.GetStream();
                stream.ReadTimeout = _options.TimeoutMilliseconds;
                stream.WriteTimeout = _options.TimeoutMilliseconds;
                _tcpClient = client;
                _stream = stream;
                _adapter = CreateAdapter(client);
            }
            catch
            {
                client.Close();
                _tcpClient = null;
                _stream = null;
                _adapter = null;
                throw;
            }
        }

        public void Disconnect()
        {
            if (_adapter != null)
            {
                _adapter.Dispose();
                _adapter = null;
            }

            _udpClient?.Dispose();
            _udpClient = null;

            if (_stream != null)
            {
                _stream.Close();
                _stream = null;
            }

            if (_tcpClient != null)
            {
                _tcpClient.Close();
                _tcpClient = null;
            }
        }

        public ValueTask DisconnectAsync(CancellationToken cancellationToken)
        {
            Disconnect();
            return default(ValueTask);
        }

        public PlcReadResult Read(string addressText, PlcDataType dataType, int elementCount, int elementOffset)
        {
            EnsureConnected();
            if (elementCount <= 0)
                elementCount = 1;

            ModbusAddress address = ModbusAddress.Parse(addressText, dataType);
            if (address.IsBitArea)
            {
                if (!ModbusDataCodec.IsBitType(dataType))
                    throw new NotSupportedException("线圈/离散输入只能按 BOOL、Coil 或 Discrete Input 类型读取。");
                int count = PlcDataTypeHelper.IsArray(dataType) ? elementCount : 1;
                ModbusAddress start = address.OffsetBits(PlcDataTypeHelper.IsArray(dataType) ? elementOffset : 0);
                bool[] bits = ReadBits(start.Area, start.Address, count);
                return new PlcReadResult(GetTypeCode(start.Area), GetTypeName(start.Area), ModbusDataCodec.DecodeBits(dataType, bits, count));
            }

            if (ModbusDataCodec.IsBitOnlyType(dataType))
                throw new NotSupportedException("Coil/Discrete Input 类型只能用于 Modbus 位区域地址。");

            if (address.IsBitArea)
                throw new NotSupportedException("线圈/离散输入只能按 BOOL、Coil 或 Discrete Input 类型读取。");

            if (IsRegisterBitAccess(address, dataType))
            {
                int count = PlcDataTypeHelper.IsArray(dataType) ? elementCount : 1;
                ModbusAddress start = address.OffsetBits(PlcDataTypeHelper.IsArray(dataType) ? elementOffset : 0);
                int registerCount = (start.BitIndex + count + 15) / 16;
                byte[] registerBytes = ReadRegisters(start.Area, start.Address, registerCount);
                return new PlcReadResult(GetTypeCode(start.Area), GetTypeName(start.Area) + ".BIT", ModbusDataCodec.DecodeRegisterBits(dataType, registerBytes, start.BitIndex, count));
            }

            bool usesCount = PlcDataTypeHelper.IsArray(dataType) || dataType == PlcDataType.String;
            int registerOffset = PlcDataTypeHelper.IsArray(dataType) ? ModbusDataCodec.GetRegisterOffset(dataType, elementOffset) : 0;
            ModbusAddress registerStart = address.OffsetRegisters(registerOffset);
            int registers = ModbusDataCodec.GetRegisterCount(dataType, usesCount ? elementCount : 1);
            byte[] data = ReadRegisters(registerStart.Area, registerStart.Address, registers);
            object value = ModbusDataCodec.DecodeRegisters(dataType, data, usesCount ? elementCount : 1, _driverOptions.ResolveDataFormat(_options.WordOrder));
            return new PlcReadResult(GetTypeCode(registerStart.Area), GetTypeName(registerStart.Area), value);
        }


        public async ValueTask<PlcReadResult> ReadAsync(
            string addressText,
            PlcDataType dataType,
            int elementCount,
            int elementOffset,
            CancellationToken cancellationToken)
        {
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if (elementCount <= 0)
                elementCount = 1;

            ModbusAddress address = ModbusAddress.Parse(addressText, dataType);
            if (address.IsBitArea)
            {
                if (!ModbusDataCodec.IsBitType(dataType))
                    throw new NotSupportedException("Modbus bit areas can only be read as BOOL, Coil, or Discrete Input types.");
                int count = PlcDataTypeHelper.IsArray(dataType) ? elementCount : 1;
                ModbusAddress start = address.OffsetBits(PlcDataTypeHelper.IsArray(dataType) ? elementOffset : 0);
                bool[] bits = await ReadBitsAsync(start.Area, start.Address, count, cancellationToken).ConfigureAwait(false);
                return new PlcReadResult(GetTypeCode(start.Area), GetTypeName(start.Area), ModbusDataCodec.DecodeBits(dataType, bits, count));
            }

            if (ModbusDataCodec.IsBitOnlyType(dataType))
                throw new NotSupportedException("Coil and Discrete Input types can only be used with Modbus bit addresses.");

            if (address.IsBitArea)
                throw new NotSupportedException("Modbus bit areas can only be read as BOOL, Coil, or Discrete Input types.");

            if (IsRegisterBitAccess(address, dataType))
            {
                int count = PlcDataTypeHelper.IsArray(dataType) ? elementCount : 1;
                ModbusAddress start = address.OffsetBits(PlcDataTypeHelper.IsArray(dataType) ? elementOffset : 0);
                int registerCount = (start.BitIndex + count + 15) / 16;
                byte[] registerBytes = await ReadRegistersAsync(start.Area, start.Address, registerCount, cancellationToken).ConfigureAwait(false);
                return new PlcReadResult(GetTypeCode(start.Area), GetTypeName(start.Area) + ".BIT", ModbusDataCodec.DecodeRegisterBits(dataType, registerBytes, start.BitIndex, count));
            }

            bool usesCount = PlcDataTypeHelper.IsArray(dataType) || dataType == PlcDataType.String;
            int registerOffset = PlcDataTypeHelper.IsArray(dataType) ? ModbusDataCodec.GetRegisterOffset(dataType, elementOffset) : 0;
            ModbusAddress registerStart = address.OffsetRegisters(registerOffset);
            int registers = ModbusDataCodec.GetRegisterCount(dataType, usesCount ? elementCount : 1);
            byte[] data = await ReadRegistersAsync(registerStart.Area, registerStart.Address, registers, cancellationToken).ConfigureAwait(false);
            object value = ModbusDataCodec.DecodeRegisters(dataType, data, usesCount ? elementCount : 1, _driverOptions.ResolveDataFormat(_options.WordOrder));
            return new PlcReadResult(GetTypeCode(registerStart.Area), GetTypeName(registerStart.Area), value);
        }

        public IList<PlcBatchReadResult> ReadMany(IList<PlcBatchReadRequest> requests)
        {
            EnsureConnected();
            return ModbusBatchReadExecutor.ReadMany(requests, new ModbusBatchReadContext
            {
                ReadBits = ReadBits,
                ReadRegisters = ReadRegisters,
                GetTypeCode = GetTypeCode,
                GetTypeName = GetTypeName,
                MaxReadBits = _driverOptions.MaxReadBits,
                MaxReadRegisters = _driverOptions.MaxReadRegisters,
                MaxGapPoints = _driverOptions.MaxBatchGapPoints,
                DataFormat = _driverOptions.ResolveDataFormat(_options.WordOrder)
            });
        }

        public async ValueTask<IList<PlcBatchReadResult>> ReadManyAsync(
            IList<PlcBatchReadRequest> requests,
            CancellationToken cancellationToken)
        {
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            return await ModbusBatchReadExecutor.ReadManyAsync(requests, new ModbusAsyncBatchReadContext
            {
                ReadBitsAsync = ReadBitsAsync,
                ReadRegistersAsync = ReadRegistersAsync,
                GetTypeCode = GetTypeCode,
                GetTypeName = GetTypeName,
                MaxReadBits = _driverOptions.MaxReadBits,
                MaxReadRegisters = _driverOptions.MaxReadRegisters,
                MaxGapPoints = _driverOptions.MaxBatchGapPoints,
                DataFormat = _driverOptions.ResolveDataFormat(_options.WordOrder)
            }, cancellationToken).ConfigureAwait(false);
        }

        public int GetBatchWriteCount(IReadOnlyList<PlcBatchWriteRequest> requests, int start)
            => ModbusBatchWrite.GetCount(requests, start, _driverOptions, _options.WordOrder);

        public async ValueTask<IReadOnlyList<Exception?>> WriteManyAsync(
            IReadOnlyList<PlcBatchWriteRequest> requests, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = ModbusBatchWrite.Prepare(requests, _driverOptions, _options.WordOrder);
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            return await batch.SendAsync(GetAdapter(), cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask WriteStringAsync(string addressText, string value, int capacity, int elementOffset, CancellationToken cancellationToken)
        {
            if (elementOffset != 0) throw new ArgumentException("Modbus 字符串不支持元素偏移，请调整起始地址。", nameof(elementOffset));
            byte[] data = PlcStringCodec.EncodeFixed(value, capacity, System.Text.Encoding.ASCII, 2);
            ModbusAddress address = ModbusAddress.Parse(addressText, PlcDataType.String);
            if (address.IsReadOnly || address.IsBitArea || address.HasBitIndex)
                throw new NotSupportedException("Modbus 字符串只能写入完整的保持寄存器。");
            if (address.Address < 0 || (long)address.Address + data.Length / 2 > 65536)
                throw new ArgumentOutOfRangeException(nameof(capacity), "字符串超出 Modbus 地址范围。");
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
            if ((capacity & 1) != 0)
            {
                byte[] tail = await ReadRegistersAsync(address.Area, address.Address + data.Length / 2 - 1, 1, cancellationToken).ConfigureAwait(false);
                PlcStringCodec.PreserveRegisterTail(data, capacity, tail);
            }
            await WriteRegistersAsync(address.Address, data, cancellationToken).ConfigureAwait(false);
        }

        public void Write(string addressText, PlcDataType dataType, string valueText, int elementOffset)
        {
            if (dataType == PlcDataType.String) throw new ArgumentException("字符串写入必须提供标签配置的长度，请使用 WriteStringAsync。");
            EnsureConnected();

            ModbusAddress address = ModbusAddress.Parse(addressText, dataType);
            if (address.IsReadOnly || dataType == PlcDataType.DiscreteInput || dataType == PlcDataType.DiscreteInputArray)
                throw new NotSupportedException("Modbus 离散输入和输入寄存器是只读区域，不能写入。");

            if (address.IsBitArea)
            {
                if (!ModbusDataCodec.IsBitType(dataType))
                    throw new NotSupportedException("线圈只能按 BOOL、Coil 或 Coil[] 类型写入。");
                bool[] values = ModbusDataCodec.EncodeBits(dataType, valueText);
                ModbusAddress start = address.OffsetBits(PlcDataTypeHelper.IsArray(dataType) ? elementOffset : 0);
                WriteBits(start.Address, values);
                return;
            }

            if (ModbusDataCodec.IsBitOnlyType(dataType))
                throw new NotSupportedException("Coil/Coil[] 类型只能用于 Modbus 线圈地址。");

            if (address.IsBitArea)
                throw new NotSupportedException("线圈只能按 BOOL、Coil 或 Coil[] 类型写入。");

            if (IsRegisterBitAccess(address, dataType))
            {
                bool[] values = ModbusDataCodec.EncodeBits(dataType, valueText);
                ModbusAddress start = address.OffsetBits(PlcDataTypeHelper.IsArray(dataType) ? elementOffset : 0);
                int registerCount = (start.BitIndex + values.Length + 15) / 16;
                byte[] current = ReadRegisters(start.Area, start.Address, registerCount);
                ModbusDataCodec.SetRegisterBits(current, start.BitIndex, values);
                WriteRegisters(start.Address, current);
                return;
            }

            int registerOffset = PlcDataTypeHelper.IsArray(dataType) ? ModbusDataCodec.GetRegisterOffset(dataType, elementOffset) : 0;
            ModbusAddress registerStart = address.OffsetRegisters(registerOffset);
            byte[] data = ModbusDataCodec.EncodeRegisters(dataType, valueText, _driverOptions.ResolveDataFormat(_options.WordOrder));
            WriteRegisters(registerStart.Address, data);
        }


        public async ValueTask WriteAsync(
            string addressText,
            PlcDataType dataType,
            string valueText,
            int elementOffset,
            CancellationToken cancellationToken)
        {
            if (dataType == PlcDataType.String) throw new ArgumentException("字符串写入必须提供标签配置的长度，请使用 WriteStringAsync。");
            await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);

            ModbusAddress address = ModbusAddress.Parse(addressText, dataType);
            if (address.IsReadOnly || dataType == PlcDataType.DiscreteInput || dataType == PlcDataType.DiscreteInputArray)
                throw new NotSupportedException("Modbus discrete inputs and input registers are read-only.");

            if (address.IsBitArea)
            {
                if (!ModbusDataCodec.IsBitType(dataType))
                    throw new NotSupportedException("Modbus coils can only be written as BOOL, Coil, or Coil[] types.");
                bool[] values = ModbusDataCodec.EncodeBits(dataType, valueText);
                ModbusAddress start = address.OffsetBits(PlcDataTypeHelper.IsArray(dataType) ? elementOffset : 0);
                await WriteBitsAsync(start.Address, values, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (ModbusDataCodec.IsBitOnlyType(dataType))
                throw new NotSupportedException("Coil and Coil[] types can only be used with Modbus coil addresses.");

            if (address.IsBitArea)
                throw new NotSupportedException("Modbus coils can only be written as BOOL, Coil, or Coil[] types.");

            if (IsRegisterBitAccess(address, dataType))
            {
                bool[] values = ModbusDataCodec.EncodeBits(dataType, valueText);
                ModbusAddress start = address.OffsetBits(PlcDataTypeHelper.IsArray(dataType) ? elementOffset : 0);
                int registerCount = (start.BitIndex + values.Length + 15) / 16;
                byte[] current = await ReadRegistersAsync(start.Area, start.Address, registerCount, cancellationToken).ConfigureAwait(false);
                ModbusDataCodec.SetRegisterBits(current, start.BitIndex, values);
                await WriteRegistersAsync(start.Address, current, cancellationToken).ConfigureAwait(false);
                return;
            }

            int registerOffset = PlcDataTypeHelper.IsArray(dataType) ? ModbusDataCodec.GetRegisterOffset(dataType, elementOffset) : 0;
            ModbusAddress registerStart = address.OffsetRegisters(registerOffset);
            byte[] data = ModbusDataCodec.EncodeRegisters(dataType, valueText, _driverOptions.ResolveDataFormat(_options.WordOrder));
            await WriteRegistersAsync(registerStart.Address, data, cancellationToken).ConfigureAwait(false);
        }

        public void Dispose()
        {
            Disconnect();
        }

        private bool[] ReadBits(ModbusArea area, int startAddress, int count)
        {
            return GetAdapter().ReadBits(area == ModbusArea.DiscreteInput, startAddress, count);
        }

        private async ValueTask<bool[]> ReadBitsAsync(
            ModbusArea area,
            int startAddress,
            int count,
            CancellationToken cancellationToken)
        {
            return await GetAdapter().ReadBitsAsync(
                area == ModbusArea.DiscreteInput,
                startAddress,
                count,
                cancellationToken).ConfigureAwait(false);
        }

        private byte[] ReadRegisters(ModbusArea area, int startAddress, int registerCount)
        {
            return GetAdapter().ReadRegisters(area == ModbusArea.InputRegister, startAddress, registerCount);
        }

        private async ValueTask<byte[]> ReadRegistersAsync(
            ModbusArea area,
            int startAddress,
            int registerCount,
            CancellationToken cancellationToken)
        {
            return await GetAdapter().ReadRegistersAsync(
                area == ModbusArea.InputRegister,
                startAddress,
                registerCount,
                cancellationToken).ConfigureAwait(false);
        }

        private void WriteBits(int startAddress, bool[] values)
        {
            GetAdapter().WriteBits(startAddress, values);
        }

        private async ValueTask WriteBitsAsync(
            int startAddress,
            bool[] values,
            CancellationToken cancellationToken)
        {
            await GetAdapter().WriteBitsAsync(startAddress, values, cancellationToken).ConfigureAwait(false);
        }

        private void WriteRegisters(int startAddress, byte[] data)
        {
            GetAdapter().WriteRegisters(startAddress, data);
        }

        private async ValueTask WriteRegistersAsync(
            int startAddress,
            byte[] data,
            CancellationToken cancellationToken)
        {
            await GetAdapter().WriteRegistersAsync(startAddress, data, cancellationToken).ConfigureAwait(false);
        }

        private void EnsureConnected()
        {
            if (!IsConnected || _adapter == null)
                Connect();
        }

        private async ValueTask EnsureConnectedAsync(CancellationToken cancellationToken)
        {
            if (!IsConnected || _adapter == null)
                await ConnectAsync(cancellationToken).ConfigureAwait(false);
        }

        private NModbusMasterAdapter CreateAdapter(TcpClient client)
        {
            var factory = new ModbusFactory();
            var capture = PlcDiagnosticTrace.Current;
            var stream = new ModbusWriteTrackingStream(new NModbus.IO.TcpClientAdapter(client));
            IModbusMaster master = factory.CreateIpMaster(capture == null ? (NModbus.IO.IStreamResource)stream :
                new ModbusDiagnosticStream(stream, capture));
            return new NModbusMasterAdapter(master, GetUnitId(), _options.TimeoutMilliseconds, _driverOptions, client);
        }

        private IModbusMasterAdapter GetAdapter()
        {
            EnsureConnected();
            return _adapter ?? throw new IOException("Modbus adapter is not connected.");
        }

        private byte GetUnitId() => _driverOptions.ResolveNetworkUnitId(_options.Rack);

        private static bool IsRegisterBitAccess(ModbusAddress address, PlcDataType dataType)
        {
            return (dataType == PlcDataType.Bool && address.HasBitIndex) ||
                   dataType == PlcDataType.BoolArray;
        }

        private static ushort GetTypeCode(ModbusArea area)
        {
            switch (area)
            {
                case ModbusArea.Coil:
                    return 0x0001;
                case ModbusArea.DiscreteInput:
                    return 0x0002;
                case ModbusArea.HoldingRegister:
                    return 0x0003;
                case ModbusArea.InputRegister:
                    return 0x0004;
                default:
                    return 0;
            }
        }

        private static string GetTypeName(ModbusArea area)
        {
            switch (area)
            {
                case ModbusArea.Coil:
                    return "Coil";
                case ModbusArea.DiscreteInput:
                    return "Discrete Input";
                case ModbusArea.HoldingRegister:
                    return "Holding Register";
                case ModbusArea.InputRegister:
                    return "Input Register";
                default:
                    return "Unknown";
            }
        }
    }
}
