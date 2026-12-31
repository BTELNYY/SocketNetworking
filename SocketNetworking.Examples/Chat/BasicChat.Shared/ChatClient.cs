using System;
using SocketNetworking;
using SocketNetworking.Client;
using SocketNetworking.Extras;
using SocketNetworking.Server;
using SocketNetworking.Shared;
using SocketNetworking.Shared.Attributes;
using SocketNetworking.Shared.NetworkObjects;
using SocketNetworking.Shared.Serialization;

namespace BasicChat.Shared
{
    public class ChatClient : TcpNetworkClient
    {
        public string RequestedName
        {
            get
            {
                return _requestedName;
            }
            set
            {
                _requestedName = value;
                if (AuthenticationProvider is CredentialsRequestAuthenticationProvider provider)
                {
                    provider.DefaultUsername = value;
                }
            }
        }

        string _requestedName;

        public ChatClient()
        {
            AutoAssignAvatar = false;
            CredentialsRequestAuthenticationProvider authenticationProvider = new CredentialsRequestAuthenticationProvider(this, true, true);
            authenticationProvider.Responded += (x) =>
            {
                if (!x.Response.Accepted)
                {
                    x.Reject("Authentication failed.");
                    return;
                }
                x.Accept();
                RequestedName = x.Response.Username;
                ServerAutoSpecifyAvatar();
            };
            AuthenticationProvider = authenticationProvider;
            AuthenticationStateChanged += () =>
            {
                if (Authenticated)
                {
                    if (NetworkManager.WhereAmI == ClientLocation.Remote)
                    {
                        ServerSendMessage(new Message()
                        {
                            Target = 0,
                            Sender = 0,
                            Color = ConsoleColor.Magenta,
                            Content = Config.MOTD,
                        });
                    }
                }
            };
        }

        public event Action<NetworkHandle, Message> MessageReceived;

        public void ClientSendMessage(string message)
        {
            Message msg = new Message
            {
                Content = message,
                Sender = Avatar.NetworkID,
                Target = 0
            };
            NetworkInvokeOnClient((Action<NetworkHandle, Message>)ServerGetMessage, msg);
            //NetworkInvoke(this, nameof(ServerGetMessage), msg);
        }

        public void ServerSendMessage(Message message)
        {
            NetworkInvokeOnClient((Action<NetworkHandle, Message>)ClientGetMessage, message);
        }

        [NetworkInvokable(NetworkDirection.Client)]
        public void ServerGetMessage(NetworkHandle handle, Message message)
        {
            if (message.Sender != Avatar.NetworkID)
            {
                Log.Warning($"Tried to send message as not myself! Avatar: {Avatar.NetworkID}, Sender: {message.Sender}");
                return;
            }
            if (string.IsNullOrWhiteSpace(message.Content))
            {
                return;
            }
            Log.Info($"Message: \"{message.Content}\", Target: {message.Target}, Source Name: {((ChatAvatar)Avatar).Name}");
            message.Color = ConsoleColor.White;
            MessageReceived?.Invoke(handle, message);
            if (message.Target == 0)
            {
                NetworkServer.NetworkInvokeOnAll((Action<NetworkHandle, Message>)ClientGetMessage, new object[] { message });
                //NetworkServer.NetworkInvokeOnAll(this, nameof(ClientGetMessage), new object[] { message });
            }
            else
            {
                INetworkObject targetAvatar = NetworkManager.GetNetworkObjectByID(message.Target).Item1;
                if (targetAvatar == null)
                {
                    return;
                }
                NetworkClient owner = targetAvatar.GetOwner();
                if (owner == null)
                {
                    return;
                }
                owner.NetworkInvokeOnClient((Action<NetworkHandle, Message>)ClientGetMessage, message);
                //owner.NetworkInvoke(this, nameof(ClientGetMessage), message);
            }
        }

        [NetworkInvokable(NetworkDirection.Server)]
        public void ClientGetMessage(NetworkHandle handle, Message message)
        {
            if (message.Sender == 0)
            {
                MessageReceived?.Invoke(handle, message);
                return;
            }
            INetworkObject obj = NetworkManager.GetNetworkObjectByID(message.Sender).Item1;
            if (obj == null)
            {
                return;
            }
            if (!(obj is ChatAvatar avatar))
            {
                return;
            }
            MessageReceived?.Invoke(handle, message);
        }
    }

    public struct Message : IByteSerializable
    {
        public string Content;

        public int Target;

        public int Sender;

        public ConsoleColor Color;

        public ByteReader Deserialize(byte[] data)
        {
            ByteReader reader = new ByteReader(data);
            Content = reader.ReadString();
            Target = reader.ReadInt();
            Sender = reader.ReadInt();
            Color = (ConsoleColor)reader.ReadByte();
            return reader;
        }

        public int GetLength()
        {
            return (int)Serialize().Length;
        }

        public ByteWriter Serialize()
        {
            ByteWriter writer = new ByteWriter();
            writer.WriteString(Content);
            writer.WriteInt(Target);
            writer.WriteInt(Sender);
            writer.WriteByte((byte)Color);
            return writer;
        }
    }
}
