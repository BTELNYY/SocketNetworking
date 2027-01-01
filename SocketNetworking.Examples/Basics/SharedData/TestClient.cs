using System;
using SocketNetworking;
using SocketNetworking.Client;
using SocketNetworking.Shared;
using SocketNetworking.Shared.Attributes;
using SocketNetworking.Shared.Streams;

namespace Basic.SharedData
{
    public class TestClient : MixedNetworkClient
    {
        [NetworkInvokable(NetworkDirection.Server)]
        private TestResult SomeNetworkMethod(NetworkHandle handle, float someFloat, int someInt, ValueTuple<int, int> values)
        {
            Log.Debug($"{someFloat}, {someInt}, {values.Item1 + values.Item2}");
            Log.Info($"Delay: {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - handle.InvocationPacket.SendTime}");
            return TestResult.Result2;
        }

        public void NetworkInvokeSomeMethod(float someFloat, int someInt)
        {
            Log.Debug($"{someFloat}, {someInt}");
            long ping = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            TestResult result = NetworkInvokeBlocking<TestResult>((Func<NetworkHandle, float, int, ValueTuple<int, int>, TestResult>)SomeNetworkMethod, maxTimeMs: 5000f, someFloat, someInt, new ValueTuple<int, int>(1, 3));
            long pong = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Log.Debug(result.ToString());
            Log.Debug($"Invoke Roundtrip time (MS): {pong - ping}");
        }

        [PacketListener(typeof(ExampleCustomPacket), NetworkDirection.Any)]
        public void Listener(ExampleCustomPacket packet, NetworkHandle handle)
        {
            Log.Info($"Got a packet! Data: {packet.Data}, Flags: {packet.Flags.GetActiveFlagsString()}, Encrypted?: {handle.WasEncrypted}");
            Log.Info($"Packet currently: {packet.Data}");
            Log.Info($"Packet struct: {packet.Struct.ToString()}");
            Log.Info($"Delay: {DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - packet.SendTime}");
        }

        public override void Init()
        {
            base.Init();
            ReadyStateChanged += TestClient_ReadyStateChanged;
            OnChannelOpen += TestClient_OnChannelOpen;
        }

        private void TestClient_OnChannelOpen(object sender, SocketNetworking.Shared.Events.ChannelOpenRequest e)
        {
            e.Accept();
        }

        private void TestClient_ReadyStateChanged(bool arg1, bool arg2)
        {
            if (Ready && CurrentClientLocation == ClientLocation.Remote)
            {
                NetworkSyncedStream stream = new NetworkSyncedStream(this, 1, 16);
                stream.StreamOpened += () =>
                {
                    stream.Write(new byte[] { 10, 63, 44, 39 }, 0, 4);
                    stream.Write(new byte[] { 12, 65, 42, 4 }, 0, 4);
                    stream.Write(new byte[] { 1, 6, 43, 3 }, 0, 4);
                    stream.Write(new byte[] { 11, 60, 40, 30 }, 0, 4);
                    stream.Write(new byte[] { 15, 67, 0, 38 }, 0, 4);
                    stream.Write(new byte[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, }, 0, 16);
                };
                stream.Open();
            }
        }
    }

    public enum TestResult
    {
        Result1,
        Result2,
        Result3,
    }
}
