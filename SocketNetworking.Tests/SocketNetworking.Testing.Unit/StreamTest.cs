using SocketNetworking.Client;
using SocketNetworking.Shared.Streams;

namespace SocketNetworking.Testing.Unit
{
    [TestClass]
    public class StreamTest
    {

    }

    public class TestStream(NetworkClient client, ushort id, int bufferSize) : NetworkSyncedStream(client, id, bufferSize)
    {
    }
}
