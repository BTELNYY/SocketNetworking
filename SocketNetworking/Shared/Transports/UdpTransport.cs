using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace SocketNetworking.Shared.Transports
{
    public class UdpTransport : NetworkTransport
    {
        public override IPEndPoint Peer
        {
            get
            {
                if (_hasConnected)
                {
                    return UdpClient.Client.RemoteEndPoint as IPEndPoint;
                }
                return _peer;
            }
        }

        private IPEndPoint _peer = new IPEndPoint(IPAddress.Any, 0);

        public override IPEndPoint LocalEndPoint => UdpClient.Client.LocalEndPoint as IPEndPoint;

        public override IPAddress PeerAddress => Peer.Address;

        public override int PeerPort => Peer.Port;

        public override bool IsConnected
        {
            get
            {
                if (_hasConnected)
                {
                    if (UdpClient == null)
                    {
                        return false;
                    }
                    if (UdpClient.Client == null)
                    {
                        return false;
                    }
                    return UdpClient.Client.Connected;
                }
                return false;
            }
        }

        protected IPEndPoint _emulatedPeer = new IPEndPoint(IPAddress.Any, 0);

        protected IPEndPoint _emulatedMe = new IPEndPoint(0, 0);

        protected bool _isServerMode = false;

        public bool IsServerMode
        {
            get
            {
                return _isServerMode;
            }
        }

        public virtual void SetupForServerUse(IPEndPoint peer, IPEndPoint me)
        {
            _hasConnected = true;
            UdpClient = new UdpClient();
            UdpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            UdpClient.Client.Bind(me);
            UdpClient.Connect(peer);
        }

        public override bool DataAvailable
        {
            get
            {
                return UdpClient.Available > 0;
            }
        }

        public override int DataAmountAvailable
        {
            get
            {
                return UdpClient.Available;
            }
        }

        public IPEndPoint BroadcastEndpoint
        {
            get
            {
                return new IPEndPoint(0, 0);
            }
        }

        public bool AllowBroadcast
        {
            get
            {
                return UdpClient.EnableBroadcast;
            }
            set
            {
                UdpClient.EnableBroadcast = value;
            }
        }

        public override Socket Socket => UdpClient.Client;

        public UdpClient UdpClient { get; set; } = new UdpClient();

        private readonly List<IPAddress> _multiCastGroups = new List<IPAddress>();

        private bool _hasConnected = false;

        public void JoinMulticastGroup(IPAddress multicastGroup)
        {
            if (_hasConnected)
            {
                Log.GlobalWarning("Can't join multicast groups if connected.");
                return;
            }
            _multiCastGroups.Add(multicastGroup);
            UdpClient.JoinMulticastGroup(multicastGroup);
        }

        public void DropMulticastGroup(IPAddress multicastGroup)
        {
            if (_hasConnected)
            {
                Log.GlobalWarning("Can't join multicast groups if connected.");
                return;
            }
            _multiCastGroups.Remove(multicastGroup);
            UdpClient.DropMulticastGroup(multicastGroup);
        }

        public bool InMulticastGroup(IPAddress multicastGroup)
        {
            return _multiCastGroups.Contains(multicastGroup);
        }

        public override void Close()
        {
            UdpClient?.Close();
            UdpClient?.Dispose();
            UdpClient = null;
        }

        public override Exception Connect(string hostname, int port)
        {
            try
            {
                UdpClient.Connect(hostname, port);
                _hasConnected = true;
                _peer = new IPEndPoint(IPAddress.Parse(hostname), port);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        public override (byte[], Exception, IPEndPoint) ReceivePacket()
        {
            try
            {
                byte[] read = Array.Empty<byte>();
                IPEndPoint peer;
                if (AllowBroadcast)
                {
                    peer = BroadcastEndpoint;
                    //Log.GlobalDebug("Waiting for BroadcastEndpoint");
                    read = UdpClient.Receive(ref peer);
                }
                else
                {
                    peer = Peer;
                    //Log.GlobalDebug($"Waiting for RemoteEndPoint. EndPoint: ${peer.Address}:{peer.Port}");
                    read = UdpClient.Receive(ref peer);
                }
                //Log.GlobalDebug(read.Length.ToString() + " ClientMode");
                ReceivedBytes += (ulong)read.Length;
                return (read, null, peer);
            }
            catch (Exception ex)
            {
                return (null, ex, null);
            }
        }

        public override int MaximumSendBytes => 65507;

        public override bool ReadTimeoutSupported => false;

        public override int ReadTimeout
        {
            get
            {
                throw new NotSupportedException();
            }
            set
            {
                throw new NotSupportedException();
            }
        }

        public override int SendBufferSize { get => UdpClient.Client.SendBufferSize; set => UdpClient.Client.SendBufferSize = value; }
        public override int ReceiveBufferSize { get => UdpClient.Client.ReceiveBufferSize; set => UdpClient.Client.ReceiveBufferSize = value; }

        public override Exception Send(byte[] data, IPEndPoint destination)
        {
            try
            {
                if (data.Length > MaximumSendBytes)
                {
                    throw new ArgumentException($"Data is too long! Maximum is {MaximumSendBytes}, Got {data.Length}");
                }
                if (_hasConnected)
                {
                    if (destination == Peer)
                    {
                        return Send(data);
                    }
                    else
                    {
                        throw new InvalidOperationException("Can't send data to arbitrary host while connected.");
                    }
                }
                int sent = UdpClient.Send(data, data.Length, destination);
                SentBytes += (ulong)sent;
                //Log.GlobalDebug("Bytes Sent: " + sent);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        public override Exception Send(byte[] data)
        {
            try
            {
                UdpClient.Send(data, data.Length);
                SentBytes += (ulong)data.Length;
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        public Exception SendBroadcast(byte[] data)
        {
            try
            {
                UdpClient.Send(data, data.Length, BroadcastEndpoint);
                SentBytes += (ulong)data.Length;
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        public async override Task<Exception> SendAsync(byte[] data, IPEndPoint destination)
        {
            try
            {
                if (_hasConnected)
                {
                    if (destination == Peer)
                    {
                        return Send(data);
                    }
                    else
                    {
                        throw new InvalidOperationException("Can't send data to arbitrary host while connected.");
                    }
                }
                int sent = await UdpClient.SendAsync(data, data.Length, destination);
                SentBytes += (ulong)sent;
                //Log.GlobalDebug("Bytes Sent: " + sent);
                return null;
            }
            catch (Exception e)
            {
                return e;
            }
        }

        public async override Task<Exception> SendAsync(byte[] data)
        {
            try
            {
                int sent = await UdpClient.SendAsync(data, data.Length);
                SentBytes += (ulong)sent;
                return null;
            }
            catch (Exception e)
            {
                return e;
            }
        }

        public async override Task<(byte[], Exception, IPEndPoint)> ReceivePacketAsync()
        {
            try
            {
                byte[] read = new byte[] { };
                IPEndPoint peer;
                UdpReceiveResult result;
                if (AllowBroadcast)
                {
                    peer = BroadcastEndpoint;
                    //Log.GlobalDebug("Waiting for BroadcastEndpoint");
                    result = await UdpClient.ReceiveAsync();
                    read = result.Buffer;
                    peer = result.RemoteEndPoint;
                }
                else
                {
                    peer = Peer;
                    //Log.GlobalDebug($"Waiting for RemoteEndPoint. EndPoint: ${peer.Address}:{peer.Port}");
                    result = await UdpClient.ReceiveAsync();
                    read = result.Buffer;
                    peer = result.RemoteEndPoint;
                }
                ReceivedBytes += (ulong)read.Length;
                //Log.GlobalDebug(read.Length.ToString() + " ClientMode");
                return (read, null, peer);
            }
            catch (Exception ex)
            {
                return (null, ex, null);
            }
        }

        public override async Task<Exception> ConnectAsync(string hostname, int port)
        {
            return await Task.Run(() =>
            {
                return Connect(hostname, port);
            });
        }

        public override async Task CloseAsync()
        {
            await Task.Run(Close);
        }

        public override int ReceiveRaw(byte[] buff, int index, int count)
        {
            return Socket.Receive(buff, index, count, SocketFlags.None);
        }

        public async override Task<int> ReceiveRawAsync(byte[] buff, int index, int count)
        {
            return await Socket.ReceiveAsync(new ArraySegment<byte>(buff, index, count), SocketFlags.None);
        }
    }
}
