using SocketNetworking.Client;
using SocketNetworking.Misc;
using SocketNetworking.Shared.Streams;

namespace SocketNetworking.Shared.Events
{
    public class ChannelOpenRequest : ChoiceEvent
    {   
        public ChannelOpenRequest()
        {
            _message = "No reason set";
        }

        public ChannelFlags ChannelFlags { get; set; }

        public NetworkClient Client { get; set; }
    }
}
