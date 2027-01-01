using SocketNetworking.Shared.Serialization;

namespace SocketNetworking.Shared.PacketSystem.Packets
{
    /// <summary>
    /// <see cref="Packet"/> used for communicating encryption data, like public keys and encrypted symmetrical keys.
    /// </summary>
    public sealed class EncryptionPacket : Packet
    {
        public override PacketType Type => PacketType.Encryption;

        public EncryptionFunction EncryptionFunction { get; set; } = EncryptionFunction.None;

        public string PublicKey { get; set; } = string.Empty;

        public byte[] SymIV { get; set; } = new byte[] { };

        public byte[] SymKey { get; set; } = new byte[] { };

        public EncryptionState State { get; set; }

        public override bool ValidatePacket()
        {
            return base.ValidatePacket();
        }

        public override ByteWriter Serialize()
        {
            if (EncryptionFunction == EncryptionFunction.SymmetricalKeySend)
            {
                Flags |= PacketFlags.AsymmetricalEncrypted;
            }
            else
            {
                Flags &= ~PacketFlags.AsymmetricalEncrypted;
                Flags &= ~PacketFlags.SymmetricalEncrypted;
            }
            ByteWriter writer = base.Serialize();
            writer.WriteByte((byte)EncryptionFunction);
            switch (EncryptionFunction)
            {
                case EncryptionFunction.AsymmetricalKeySend:
                    writer.WriteString(PublicKey);
                    break;
                case EncryptionFunction.SymmetricalKeySend:
                    writer.WriteByteArray(SymIV);
                    writer.WriteByteArray(SymKey);
                    break;
                case EncryptionFunction.UpdateEncryptionStatus:
                    writer.WriteByte((byte)State);
                    break;
                default:
                    break;
            }
            return writer;
        }

        public override ByteReader Deserialize(byte[] data)
        {
            ByteReader reader = base.Deserialize(data);
            EncryptionFunction = (EncryptionFunction)reader.ReadByte();
            switch (EncryptionFunction)
            {
                case EncryptionFunction.AsymmetricalKeySend:
                    PublicKey = reader.ReadString();
                    break;
                case EncryptionFunction.SymmetricalKeySend:
                    SymIV = reader.ReadByteArray();
                    SymKey = reader.ReadByteArray();
                    break;
                case EncryptionFunction.UpdateEncryptionStatus:
                    State = (EncryptionState)reader.ReadByte();
                    break;
                default:
                    break;
            }
            return reader;
        }
    }

    public enum EncryptionFunction : byte
    {
        None,
        AsymmetricalKeySend,
        AsymmetricalKeyReceive,
        SymmetricalKeySend,
        SymmetricalKeyReceive,
        UpdateEncryptionStatus,
    }
}
