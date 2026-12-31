using System;
using System.Collections.Generic;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SocketNetworking.Shared.Transports
{
    public class UdpTransport : NetworkTransport
    {
        public override IPEndPoint Peer
        {
            get
            {
                if (IsServerMode)
                {
                    return _emulatedPeer;
                }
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

        public bool OverrideConnectedState { get; set; } = false;

        public bool OverrideConnectedStateValue { get; set; } = true;

        public override bool IsConnected
        {
            get
            {
                if (IsServerMode)
                {
                    return _serverIsConnected;
                }
                if (OverrideConnectedState)
                {
                    return OverrideConnectedStateValue;
                }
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

        private bool _serverIsConnected = false;

        public virtual void SetupForServerUse(IPEndPoint peer, IPEndPoint me)
        {
            _isServerMode = true;
            _serverIsConnected = true;
            _emulatedPeer = peer;
            _emulatedMe = me;
        }

        public virtual void ServerReceive(byte[] data, IPEndPoint endPoint)
        {
            _receivedBytes.Writer.TryWrite((data, endPoint));
        }

        public virtual async Task ServerReceiveAsync(byte[] data, IPEndPoint endPoint)
        {
            await _receivedBytes.Writer.WriteAsync((data, endPoint));
        }

        Channel<ValueTuple<byte[], IPEndPoint>> _receivedBytes = Channel.CreateUnbounded<ValueTuple<byte[], IPEndPoint>>();

        public override bool DataAvailable
        {
            get
            {
                if (IsServerMode)
                {
                    return _receivedBytes.Reader.Count > 0;
                }
                else
                {
                    return UdpClient.Available > 0;
                }
            }
        }

        public override int DataAmountAvailable
        {
            get
            {
                if (IsServerMode)
                {
                    _receivedBytes.Reader.TryPeek(out (byte[], IPEndPoint) item);
                    return item.Item1.Length;
                }
                else
                {
                    return UdpClient.Available;
                }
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

        private List<IPAddress> _multiCastGroups = new List<IPAddress>();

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
            if (_isServerMode)
            {
                UdpClient = null;
                _serverIsConnected = false;
                _receivedBytes = null;
                return;
            }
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
            if (IsServerMode)
            {
                while (_receivedBytes.Reader.Count == 0)
                {
                    //do nothing.
                }
                _receivedBytes.Reader.TryPeek(out (byte[], IPEndPoint) result);
                //Log.GlobalDebug(result.Item1.Length.ToString() + " ServerMode");
                ReceivedBytes += (ulong)result.Item1.Length;
                return (result.Item1, null, _emulatedPeer);
            }
            else
            {
                try
                {
                    byte[] read = new byte[] { };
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
                    Log.GlobalWarning("Tried to send data to random host while connected!");
                    Send(data);
                    return null;
                }
                int sent;
                if (IsServerMode)
                {
                    sent = UdpClient.Send(data, data.Length, _emulatedPeer);
                }
                else
                {
                    sent = UdpClient.Send(data, data.Length, _peer);
                }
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
                    Log.GlobalWarning("Tried to send data to random host while connected!");
                    Send(data);
                    return null;
                }
                int sent;
                if (IsServerMode)
                {
                    sent = await UdpClient.SendAsync(data, data.Length, _emulatedPeer);
                }
                else
                {
                    sent = await UdpClient.SendAsync(data, data.Length, _peer);
                }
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
            if (IsServerMode)
            {
                while (_receivedBytes.Reader.Count == 0)
                {
                    //do nothing.
                }
                (byte[], IPEndPoint) result = await _receivedBytes.Reader.ReadAsync();
                //Log.GlobalDebug(result.Item1.Length.ToString() + " ServerMode");
                ReceivedBytes += (ulong)result.Item1.Length;
                return (result.Item1, null, _emulatedPeer);
            }
            else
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
            if (IsServerMode)
            {
                int read = 0;
                while (read < count)
                {
                    bool success = _receivedBytes.Reader.TryRead(out (byte[], IPEndPoint) result);
                    if (!success)
                    {
                        continue;
                    }
                    Array.Copy(result.Item1, 0, buff, read, result.Item1.Length);
                    read += result.Item1.Length;
                }
                return Math.Min(count, read);
            }
            else
            {
                return Socket.Receive(buff, index, count, SocketFlags.None);
            }
        }

        public async override Task<int> ReceiveRawAsync(byte[] buff, int index, int count)
        {
            if (IsServerMode)
            {
                int read = 0;
                while (read < count)
                {
                    (byte[], IPEndPoint) result = await _receivedBytes.Reader.ReadAsync();
                    Array.Copy(result.Item1, 0, buff, read, result.Item1.Length);
                    read += result.Item1.Length;
                }
                return Math.Min(count, read);
            }
            else
            {
                return await Socket.ReceiveAsync(new ArraySegment<byte>(buff, index, count), SocketFlags.None);
            }
        }
    }
}
