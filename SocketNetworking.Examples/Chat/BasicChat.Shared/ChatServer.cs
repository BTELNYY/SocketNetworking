using System;
using System.Linq;
using SocketNetworking.Server;
using SocketNetworking.Shared;

namespace BasicChat.Shared
{
    public class ChatServer : TcpNetworkServer
    {
        public static void SendMessage(Message message)
        {
            foreach (ChatClient client in Clients.Cast<ChatClient>())
            {
                client.NetworkInvokeOnClient((Action<NetworkHandle, Message>)client.ClientGetMessage, message);
            }
        }
    }
}