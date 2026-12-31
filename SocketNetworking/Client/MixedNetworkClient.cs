using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using SocketNetworking.Shared;
using SocketNetworking.Shared.Attributes;
using SocketNetworking.Shared.PacketSystem;
using SocketNetworking.Shared.Serialization;
using SocketNetworking.Shared.Transports;

namespace SocketNetworking.Client
{
    /// <summary>
    /// The <see cref="MixedNetworkClient"/> class is responsible for handling communication with a <see cref="SocketNetworking.Shared.Transports.TcpTransport"/> and a <see cref="Shared.Transports.UdpTransport"/> as transports. Both transports are used to send data, but the <see cref="PacketFlags.Priority"/> flag must be flipped on <see cref="Packet"/>s in order for them to be sent via UDP.
    /// </summary>
    public class MixedNetworkClient : TcpNetworkClient
    {
        public MixedNetworkClient() : base()
        {
            Transport = new TcpTransport();
        }

        public override ulong BytesSent => base.BytesSent + UdpTransport.SentBytes;

        public override ulong BytesReceived => base.BytesReceived + UdpTransport.ReceivedBytes;

        protected override void OnLocalStopClient()
        {
            UdpTransport?.Close();
            base.OnLocalStopClient();
        }

        protected override void OnRemoteStopClient()
        {
            UdpTransport?.Close();
            base.OnRemoteStopClient();
        }

        public int UDPFailures = 0;

        public int InitialUDPKey = 0;

        public override NetworkTransport Transport
        {
            get
            {
                return base.Transport;
            }
            set
            {
                if (value is TcpTransport tcpTransport)
                {
                    base.Transport = tcpTransport;
                }
                else if (value is UdpTransport udpTransport)
                {
                    UdpTransport = udpTransport;
                }
                else
                {
                    throw new ArgumentException("MixeClients only support TCP and UDP transports!");
                }
            }
        }

        public new TcpTransport TcpTransport
        {
            get
            {
                return (TcpTransport)Transport;
            }
            set
            {
                Transport = value;
            }
        }

        private UdpTransport _transport = new UdpTransport();

        public UdpTransport UdpTransport
        {
            get
            {
                return _transport;
            }
            set
            {
                _transport = value;
            }
        }


        protected override void SendNextPacketInternal()
        {
            if (NoPacketHandling)
            {
                return;
            }
            if (NoPacketSending)
            {
                return;
            }
            if (_toSendPackets.Reader.Count == 0)
            {
                //Log.Debug("Nothing to send.");
                return;
            }
            Packet packet = _toSendPackets.Reader.ReadAsync().Result;
            PreparePacket(ref packet);
            if (!InvokePacketSendRequest(packet))
            {
                Log.Debug("Packet send was rejected.");
                return;
            }
            if (packet.Flags.HasFlag(PacketFlags.Priority))
            {
                packet.Destination = UdpTransport.Peer;
            }
            byte[] fullBytes = SerializePacket(packet);
            if (fullBytes == null)
            {
                return;
            }
            try
            {
                Exception ex;
                if (packet.Flags.HasFlag(PacketFlags.Priority))
                {
                    if (!UdpTransport.IsConnected)
                    {
                        throw new InvalidOperationException("Trying to send Priority packets when priority is not available.");
                    }
                    ex = UdpTransport.Send(fullBytes, packet.Destination);
                    MirrorSend(fullBytes);
                }
                else
                {
                    if (!TcpTransport.IsConnected)
                    {
                        throw new InvalidOperationException("Trying to send packets when transport is not connected!");
                    }
                    ex = Transport.Send(fullBytes, packet.Destination);
                    MirrorSend(fullBytes);
                }
                if (ex != null)
                {
                    throw ex;
                }
                //Log.Debug("Packet sent! " + packet.ToString());
            }
            catch (Exception ex)
            {
                Log.Error("Failed to send packet! Error:\n" + ex.ToString());
                NetworkErrorData networkErrorData = new NetworkErrorData("Failed to send packet: " + ex.ToString(), true);
                InvokeConnectionError(networkErrorData);
            }
            InvokePacketSent(packet);
        }

        protected override async Task SendNextPacketInternalAsync()
        {
            if (NoPacketHandling)
            {
                return;
            }
            if (NoPacketSending)
            {
                return;
            }
            Packet packet = await _toSendPackets.Reader.ReadAsync();
            PreparePacket(ref packet);
            if (!InvokePacketSendRequest(packet))
            {
                Log.Debug("Packet send was rejected.");
                return;
            }
            if (packet.Flags.HasFlag(PacketFlags.Priority))
            {
                packet.Destination = UdpTransport.Peer;
            }
            byte[] fullBytes = SerializePacket(packet);
            if (fullBytes == null)
            {
                return;
            }
            try
            {
                Exception ex;
                if (packet.Flags.HasFlag(PacketFlags.Priority))
                {
                    if (!UdpTransport.IsConnected)
                    {
                        throw new InvalidOperationException("Trying to send Priority packets when priority is not available.");
                    }
                    ex = await UdpTransport.SendAsync(fullBytes, packet.Destination);
                    await MirrorSendAsync(fullBytes);
                }
                else
                {
                    if (!TcpTransport.IsConnected)
                    {
                        throw new InvalidOperationException("Trying to send packets when transport is not connected!");
                    }
                    ex = await Transport.SendAsync(fullBytes, packet.Destination);
                    await MirrorSendAsync(fullBytes);
                }
                if (ex != null)
                {
                    throw ex;
                }
                //Log.Debug("Packet sent! " + packet.ToString());
            }
            catch (Exception ex)
            {
                Log.Error("Failed to send packet! Error:\n" + ex.ToString());
                NetworkErrorData networkErrorData = new NetworkErrorData("Failed to send packet: " + ex.ToString(), true);
                InvokeConnectionError(networkErrorData);
            }
            InvokePacketSent(packet);
        }

        private List<OrderedPacketData> lastPackets = new List<OrderedPacketData>();

        protected override void HandlePacket(PacketHeader header, byte[] fullPacket)
        {
            if (header.Flags.HasFlag(PacketFlags.KeepInOrder))
            {
                if (header.Flags.HasFlag(PacketFlags.IsTargeted))
                {
                    TargetedPacket packet = new TargetedPacket();
                    packet.Deserialize(fullPacket);
                    int index = lastPackets.FindIndex(x => x.Target == packet.NetworkIDTarget && x.Header.Flags == packet.Flags && x.Header.Type == packet.Type);
                    if (index != -1)
                    {
                        long sendTime = lastPackets[index].SendTime;
                        if (sendTime > packet.SendTime)
                        {
                            Log.Warning($"Dropping {packet}. Out of order packet!");
                            return;
                        }
                    }
                    else
                    {
                        OrderedPacketData packetData = new OrderedPacketData();
                        packetData.FullPacket = fullPacket;
                        packetData.SendTime = packet.SendTime;
                        packetData.Target = packet.NetworkIDTarget;
                        packetData.Header = header;
                        lastPackets.Add(packetData);
                    }
                }
                else
                {
                    Packet packet = new Packet();
                    packet.Deserialize(fullPacket);
                    int index = lastPackets.FindIndex(x => x.Header.Size == packet.Size && x.Header.Flags == packet.Flags && x.Header.Type == packet.Type);
                    if (index != -1)
                    {
                        long sendTime = lastPackets[index].SendTime;
                        if (sendTime > packet.SendTime)
                        {
                            Log.Warning($"Dropping {packet}. Out of order packet!");
                            return;
                        }
                    }
                    else
                    {
                        OrderedPacketData packetData = new OrderedPacketData();
                        packetData.FullPacket = fullPacket;
                        packetData.SendTime = packet.SendTime;
                        packetData.Target = -1;
                        packetData.Header = header;
                        lastPackets.Add(packetData);
                    }
                }
            }
            base.HandlePacket(header, fullPacket);
        }

        private struct OrderedPacketData
        {
            public PacketHeader Header;

            public byte[] FullPacket;

            public long SendTime;

            public int Target;
        }

        protected override void RawReader()
        {
            base.RawReader();
            if (_shuttingDown)
            {
                return;
            }
            if (!UdpTransport.IsConnected)
            {
                return;
            }
            if (!UdpTransport.DataAvailable)
            {
                return;
            }
            (byte[], Exception, IPEndPoint) packet = UdpTransport.ReceivePacket();
            MirrorRead(packet.Item1);
            if (packet.Item2 != null)
            {
                Log.Error(packet.Item2.ToString());
                return;
            }
            if (packet.Item1.Length == 0)
            {
                return;
            }
            DeserializeRetry(packet.Item1, packet.Item3);
        }

        protected override async Task RawReaderAsync()
        {
            base.RawReader();
            if (_shuttingDown)
            {
                return;
            }
            if (!UdpTransport.IsConnected)
            {
                return;
            }
            if (!UdpTransport.DataAvailable)
            {
                return;
            }
            (byte[], Exception, IPEndPoint) packet = await UdpTransport.ReceivePacketAsync();
            await MirrorReadAsync(packet.Item1);
            if (packet.Item2 != null)
            {
                Log.Error(packet.Item2.ToString());
                return;
            }
            if (packet.Item1.Length == 0)
            {
                return;
            }
            DeserializeRetry(packet.Item1, packet.Item3);
        }

        bool _udpConnected = false;

        public override void InitRemoteClient(int clientId, NetworkTransport socket)
        {
            ClientIdUpdated += MixedNetworkClient_ClientIdUpdated;
            base.InitRemoteClient(clientId, socket);
        }

        private void MixedNetworkClient_ClientIdUpdated()
        {
            if (_udpConnected)
            {
                return;
            }
            Random random = new Random();
            InitialUDPKey = random.Next(int.MinValue, int.MaxValue);
            ServerSendUDPInfo(InitialUDPKey);
            _udpConnected = true;
        }

        private void ServerSendUDPInfo(int passKey)
        {
            NetworkInvokeOnClient((Action<int>)ClientReceiveUDPInfo, passKey);
        }

        [NetworkInvokable(NetworkDirection.Server)]
        private void ClientReceiveUDPInfo(int passKey)
        {
            if (_udpConnected)
            {
                return;
            }
            Log.Info($"Connecting to {Transport.PeerAddress.ToString()}:{Transport.Peer.Port} on UDP...");
            Exception ex = UdpTransport.Connect(Transport.PeerAddress.ToString(), Transport.Peer.Port);
            if (ex != null)
            {
                Disconnect("[Client] UDP Connection Failed.");
            }
            else
            {
                _udpConnected = true;
                InitialUDPKey = passKey;
                ByteWriter writer = new ByteWriter();
                writer.WriteInt(ClientID);
                writer.WriteInt(InitialUDPKey);
                UdpTransport.Send(writer.Data);
            }
        }
    }

    public struct UDPConnectionDatagram : IByteSerializable
    {
        public int ClientId;

        public int PassKey;

        public ByteReader Deserialize(byte[] data)
        {
            ByteReader reader = new ByteReader(data);
            ClientId = reader.ReadInt();
            PassKey = reader.ReadInt();
            return reader;
        }

        public int GetLength()
        {
            return sizeof(int) * 2;
        }

        public ByteWriter Serialize()
        {
            ByteWriter writer = new ByteWriter();
            writer.WriteInt(ClientId);
            writer.WriteInt(PassKey);
            return writer;
        }
    }
}
