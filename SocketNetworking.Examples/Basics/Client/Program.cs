using System;
using System.Threading.Tasks;
using Basic.SharedData;
using SocketNetworking;
using SocketNetworking.Client;
using SocketNetworking.Shared;

namespace Basic.Client
{
    public class Program
    {
        public static NetworkClient Client;

        static readonly string Title = "ClientID: {id}, Latency: {ms}, Rx: {rxb}, Tx: {txb}";

        public static void Main(string[] args)
        {
            Log.Levels = Log.FULL_LOG;
            Log.OnLog += ExampleLogger.HandleNetworkLog;
            NetworkManager.ImportAssembly(Utility.GetAssembly());
            TestClient client = new TestClient();
            Client = client;
            client.InitLocalClient();
            client.ClientStopped += Client_Stopped;
            client.ReadyStateChanged += Client_ReadyStateChanged;
            client.ChannelOpened += Client_ChannelOpened;
            //This allows untrusted root certificates if you are using it.
            client.AllowUntrustedRootCertificates = true;
            //Accept all streams
            client.Streams.StreamOpenRequest += (sender, @event) =>
            {
                @event.Accept();
            };
            client.ClientIdUpdated += () =>
            {
                Console.Title = Title.Replace("{id}", client.ClientID.ToString()).Replace("{ms}", client.Latency.ToString()).Replace("{rxb}", client.BytesReceived.ToString()).Replace("{txb}", client.BytesSent.ToString());
            };
            client.LatencyChanged += (latency) =>
            {
                Console.Title = Title.Replace("{id}", client.ClientID.ToString()).Replace("{ms}", client.Latency.ToString()).Replace("{rxb}", client.BytesReceived.ToString()).Replace("{txb}", client.BytesSent.ToString());
            };
            client.Connect("127.0.0.1", 7777);
        }

        private static void Client_ChannelOpened(SocketNetworking.Shared.Streams.NetworkChannel obj)
        {
            Client.Log.Info($"Channel {obj.Id} opened.");
            _ = Task.Run(async () =>
            {
                await Task.Delay(1000 * 3);
                Client.CloseChannel(obj.Id);
            });
        }

        private static void Client_ReadyStateChanged(bool old, bool @new)
        {
            if (@new)
            {
                for (int i = 0; i < 5; i++)
                {
                    Client.OpenChannel();
                }
            }
        }

        private static void Client_Stopped()
        {
            Client = null;
            Console.WriteLine("Client stopped, press any key to continue.....");
            Console.ReadKey();
            Environment.Exit(0);
        }
    }
}
