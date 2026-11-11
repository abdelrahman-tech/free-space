using System.Text;
using FreeSpace.Infrastructure.Postgres;
using FreeSpace.TestKit;

namespace FreeSpace.Infrastructure.Tests.Postgres;

public sealed class PgMessageBuilderFramingTests
{
    [Fact]
    public void Begin_TypedMessage_WritesTypeThenPatchedLength()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'Q');
        builder.WriteCString("SELECT 1");
        builder.End();
        Assert.Equal(new byte[] { (byte)'Q', 0, 0, 0, 13 }.Concat(Encoding.ASCII.GetBytes("SELECT 1\0")).ToArray(), builder.Written.ToArray());
    }

    [Fact]
    public void Begin_ZeroTypeByte_WritesOnlyTheLengthPrefix()
    {
        PgMessageBuilder builder = new();
        builder.Begin(0);
        builder.WriteInt32(80877103);
        builder.End();
        Assert.Equal(new byte[] { 0, 0, 0, 8, 0x04, 0xD2, 0x16, 0x2F }, builder.Written.ToArray());
    }

    [Fact]
    public void Begin_WhileAnotherMessageIsOpen_Throws()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'Q');
        Assert.Throws<InvalidOperationException>(() => builder.Begin((byte)'Q'));
    }

    [Fact]
    public void Begin_TwoMessagesBackToBack_KeepEachOwnLength()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'S'); builder.End();
        builder.Begin((byte)'X'); builder.End();
        Assert.Equal(new byte[] { (byte)'S', 0, 0, 0, 4, (byte)'X', 0, 0, 0, 4 }, builder.Written.ToArray());
    }

    [Fact]
    public void Begin_AfterEnd_AcceptsTheNextMessage()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'S'); builder.End();
        builder.Begin((byte)'S');
        builder.End();
        Assert.Equal(10, builder.Written.Length);
    }

    [Fact] public void End_WithoutBegin_Throws() => Assert.Throws<InvalidOperationException>(() => new PgMessageBuilder().End());

    [Fact]
    public void End_CalledTwice_ThrowsOnTheSecondCall()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'S');
        builder.End();
        Assert.Throws<InvalidOperationException>(() => builder.End());
    }

    [Fact]
    public void End_LengthCountsItselfButNotTheTypeByte()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'d');
        builder.WriteBytes(new byte[100]);
        builder.End();
        Assert.Equal(104, new PgPayloadReader(builder.Written.ToArray()[1..5]).ReadInt32());
    }

    [Fact]
    public void End_AMessageLargerThanTheMaximum_Throws()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'d');
        builder.WriteBytes(new byte[PgProtocol.MaximumMessageLength + 1]);
        Assert.Throws<PgProtocolException>(() => builder.End());
    }

    [Fact]
    public void End_AMessageExactlyAtTheMaximum_IsAccepted()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'d');
        builder.WriteBytes(new byte[PgProtocol.MaximumMessageLength - 4]);
        builder.End();
        Assert.Equal(PgProtocol.MaximumMessageLength + 1, builder.Written.Length);
    }

    [Fact]
    public void Clear_ResetsTheBufferAndAnyOpenMessage()
    {
        PgMessageBuilder builder = new();
        builder.Begin((byte)'Q');
        builder.WriteByte(1);
        builder.Clear();
        Assert.Equal(0, builder.Written.Length);
        builder.Begin((byte)'S');   // would throw if the open message survived Clear
        builder.End();
        Assert.Equal(5, builder.Written.Length);
    }

    [Fact] public void Clear_OnAnEmptyBuilder_IsHarmless() { PgMessageBuilder builder = new(); builder.Clear(); Assert.Equal(0, builder.Written.Length); }
    [Fact] public void Clear_AfterALargeWrite_KeepsTheBuilderUsable() { PgMessageBuilder builder = new(); builder.WriteBytes(new byte[10_000]); builder.Clear(); builder.WriteByte(5); Assert.Equal(new byte[] { 5 }, builder.Written.ToArray()); }
    [Fact] public void Clear_BetweenFinishedMessages_DropsThePreviousBytes() { PgMessageBuilder builder = new(); builder.Begin((byte)'S'); builder.End(); builder.Clear(); builder.Begin((byte)'X'); builder.End(); Assert.Equal(new byte[] { (byte)'X', 0, 0, 0, 4 }, builder.Written.ToArray()); }
    [Fact] public void Clear_CalledRepeatedly_RemainsEmpty() { PgMessageBuilder builder = new(); builder.WriteByte(1); builder.Clear(); builder.Clear(); Assert.Equal(0, builder.Written.Length); }
    [Fact] public void Clear_ThenEnd_Throws() { PgMessageBuilder builder = new(); builder.Begin((byte)'S'); builder.Clear(); Assert.Throws<InvalidOperationException>(() => builder.End()); }
}

public sealed class PgMessageBuilderWriteTests
{
    [Theory]
    [InlineData((short)0x0102, new byte[] { 1, 2 })]
    [InlineData((short)0, new byte[] { 0, 0 })]
    [InlineData((short)-1, new byte[] { 255, 255 })]
    [InlineData(short.MaxValue, new byte[] { 0x7F, 0xFF })]
    [InlineData(short.MinValue, new byte[] { 0x80, 0 })]
    public void WriteInt16_IsBigEndian(short value, byte[] expected)
    {
        PgMessageBuilder builder = new();
        builder.WriteInt16(value);
        Assert.Equal(expected, builder.Written.ToArray());
    }

    [Theory]
    [InlineData(0x01020304, new byte[] { 1, 2, 3, 4 })]
    [InlineData(0, new byte[] { 0, 0, 0, 0 })]
    [InlineData(-1, new byte[] { 255, 255, 255, 255 })]
    [InlineData(int.MaxValue, new byte[] { 0x7F, 255, 255, 255 })]
    [InlineData(int.MinValue, new byte[] { 0x80, 0, 0, 0 })]
    public void WriteInt32_IsBigEndian(int value, byte[] expected)
    {
        PgMessageBuilder builder = new();
        builder.WriteInt32(value);
        Assert.Equal(expected, builder.Written.ToArray());
    }

    [Fact] public void WriteByte_AppendsOneByte() { PgMessageBuilder builder = new(); builder.WriteByte(0xAB); Assert.Equal(new byte[] { 0xAB }, builder.Written.ToArray()); }
    [Fact] public void WriteByte_PreservesOrder() { PgMessageBuilder builder = new(); builder.WriteByte(1); builder.WriteByte(2); builder.WriteByte(3); Assert.Equal(new byte[] { 1, 2, 3 }, builder.Written.ToArray()); }
    [Fact] public void WriteByte_ZeroAndMaximumValues() { PgMessageBuilder builder = new(); builder.WriteByte(0); builder.WriteByte(255); Assert.Equal(new byte[] { 0, 255 }, builder.Written.ToArray()); }
    [Fact] public void WriteByte_PastTheInitialCapacity_GrowsTheBuffer() { PgMessageBuilder builder = new(); for (int index = 0; index < 2000; index++) builder.WriteByte((byte)index); Assert.Equal(2000, builder.Written.Length); Assert.Equal((byte)(1999 % 256), builder.Written.Span[1999]); }
    [Fact] public void WriteByte_MixedWithWiderWrites_KeepsAlignmentFree() { PgMessageBuilder builder = new(); builder.WriteByte(9); builder.WriteInt32(1); Assert.Equal(new byte[] { 9, 0, 0, 0, 1 }, builder.Written.ToArray()); }

    [Fact] public void WriteCString_EncodesUtf8AndTerminates() { PgMessageBuilder builder = new(); builder.WriteCString("é€"); Assert.Equal(new byte[] { 0xC3, 0xA9, 0xE2, 0x82, 0xAC, 0 }, builder.Written.ToArray()); }
    [Fact] public void WriteCString_EmptyString_WritesOnlyTheTerminator() { PgMessageBuilder builder = new(); builder.WriteCString(string.Empty); Assert.Equal(new byte[] { 0 }, builder.Written.ToArray()); }
    [Fact] public void WriteCString_EmbeddedNul_IsRejected() => Assert.Throws<ArgumentException>(() => new PgMessageBuilder().WriteCString("a\0b"));
    [Fact] public void WriteCString_LoneSurrogate_IsRejectedByStrictUtf8() => Assert.Throws<EncoderFallbackException>(() => new PgMessageBuilder().WriteCString("\ud800"));
    [Fact] public void WriteCString_RejectedString_LeavesNothingWritten() { PgMessageBuilder builder = new(); Assert.Throws<ArgumentException>(() => builder.WriteCString("x\0")); Assert.Equal(0, builder.Written.Length); }
    [Fact] public void WriteCString_SurrogatePair_EncodesAsFourBytes() { PgMessageBuilder builder = new(); builder.WriteCString("😀"); Assert.Equal(new byte[] { 0xF0, 0x9F, 0x98, 0x80, 0 }, builder.Written.ToArray()); }

    [Fact]
    public void WriteBytes_GrowsPastTheInitialBuffer()
    {
        PgMessageBuilder builder = new();
        byte[] big = Enumerable.Range(0, 5000).Select(value => (byte)value).ToArray();
        builder.WriteBytes(big);
        builder.WriteByte(7);
        Assert.Equal(5001, builder.Written.Length);
        Assert.Equal(big, builder.Written.Span[..5000].ToArray());
        Assert.Equal((byte)7, builder.Written.Span[5000]);
    }

    [Fact] public void WriteBytes_EmptySpan_WritesNothing() { PgMessageBuilder builder = new(); builder.WriteBytes([]); Assert.Equal(0, builder.Written.Length); }
    [Fact] public void WriteBytes_CopiesTheInput() { PgMessageBuilder builder = new(); byte[] input = [1, 2, 3]; builder.WriteBytes(input); input[0] = 99; Assert.Equal(new byte[] { 1, 2, 3 }, builder.Written.ToArray()); }
    [Fact] public void WriteBytes_Repeatedly_Concatenates() { PgMessageBuilder builder = new(); builder.WriteBytes([1]); builder.WriteBytes([2, 3]); Assert.Equal(new byte[] { 1, 2, 3 }, builder.Written.ToArray()); }
    [Fact] public void WriteBytes_ExactlyFillingTheBuffer_ThenOneMore_Grows() { PgMessageBuilder builder = new(); builder.WriteBytes(new byte[512]); builder.WriteByte(1); Assert.Equal(513, builder.Written.Length); }
}

public sealed class PgPayloadReaderTests
{
    [Fact] public void ReadByte_ReturnsBytesInOrder() { PgPayloadReader reader = new([9, 8]); Assert.Equal((byte)9, reader.ReadByte()); Assert.Equal((byte)8, reader.ReadByte()); Assert.Equal(0, reader.Remaining); }
    [Fact] public void ReadByte_PastTheEnd_Throws() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([]).ReadByte());
    [Fact] public void ReadByte_ExhaustedAfterLastByte_Throws() { PgPayloadReader reader = new([1]); reader.ReadByte(); Assert.Throws<PgProtocolException>(() => reader.ReadByte()); }
    [Fact] public void ReadByte_MaximumValue_IsNotSignExtended() => Assert.Equal((byte)255, new PgPayloadReader([255]).ReadByte());
    [Fact] public void ReadByte_FailedRead_DoesNotMoveThePosition() { PgPayloadReader reader = new([]); Assert.Throws<PgProtocolException>(() => reader.ReadByte()); Assert.Equal(0, reader.Remaining); }

    [Fact] public void ReadInt16_IsBigEndianAndSigned() => Assert.Equal((short)-2, new PgPayloadReader([0xFF, 0xFE]).ReadInt16());
    [Fact] public void ReadInt16_WithOneByteLeft_Throws() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([1]).ReadInt16());
    [Fact] public void ReadInt16_Zero() => Assert.Equal((short)0, new PgPayloadReader([0, 0]).ReadInt16());
    [Fact] public void ReadInt16_MaximumAndMinimum() { Assert.Equal(short.MaxValue, new PgPayloadReader([0x7F, 0xFF]).ReadInt16()); Assert.Equal(short.MinValue, new PgPayloadReader([0x80, 0]).ReadInt16()); }
    [Fact] public void ReadInt16_AdvancesByTwo() { PgPayloadReader reader = new([0, 1, 0, 2, 9]); reader.ReadInt16(); reader.ReadInt16(); Assert.Equal(1, reader.Remaining); }

    [Fact] public void ReadInt32_IsBigEndianAndSigned() => Assert.Equal(-2, new PgPayloadReader([0xFF, 0xFF, 0xFF, 0xFE]).ReadInt32());
    [Fact] public void ReadInt32_MaximumValue() => Assert.Equal(int.MaxValue, new PgPayloadReader([0x7F, 0xFF, 0xFF, 0xFF]).ReadInt32());
    [Fact] public void ReadInt32_MinimumValue() => Assert.Equal(int.MinValue, new PgPayloadReader([0x80, 0, 0, 0]).ReadInt32());
    [Fact] public void ReadInt32_WithThreeBytesLeft_Throws() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([1, 2, 3]).ReadInt32());
    [Fact] public void ReadInt32_AfterAByte_ReadsTheNextFour() { PgPayloadReader reader = new([7, 0, 0, 1, 0]); reader.ReadByte(); Assert.Equal(256, reader.ReadInt32()); }

    [Fact] public void ReadBytes_ReturnsACopyOfTheRequestedRange() { PgPayloadReader reader = new([1, 2, 3, 4]); reader.ReadByte(); Assert.Equal(new byte[] { 2, 3 }, reader.ReadBytes(2)); }
    [Fact] public void ReadBytes_ZeroLength_ReturnsEmpty() => Assert.Empty(new PgPayloadReader([1]).ReadBytes(0));
    [Fact] public void ReadBytes_NegativeLength_Throws() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([1]).ReadBytes(-1));
    [Fact] public void ReadBytes_MoreThanRemaining_Throws() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([1, 2]).ReadBytes(3));
    [Fact] public void ReadBytes_IntMaxValue_ThrowsWithoutOverflowing() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([1, 2]).ReadBytes(int.MaxValue));
    [Fact] public void ReadBytes_ExactRemainder_Succeeds() => Assert.Equal(new byte[] { 1, 2 }, new PgPayloadReader([1, 2]).ReadBytes(2));

    [Fact] public void ReadCString_StopsAtTheTerminator() { PgPayloadReader reader = new([(byte)'h', (byte)'i', 0, (byte)'x']); Assert.Equal("hi", reader.ReadCString()); Assert.Equal(1, reader.Remaining); }
    [Fact] public void ReadCString_EmptyString_Works() => Assert.Equal(string.Empty, new PgPayloadReader([0]).ReadCString());
    [Fact] public void ReadCString_WithoutTerminator_Throws() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([(byte)'a']).ReadCString());
    [Fact] public void ReadCString_InvalidUtf8_Throws() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([0xFF, 0xFE, 0]).ReadCString());
    [Fact] public void ReadCString_MultiByteCharacters_RoundTrip() => Assert.Equal("é€😀", new PgPayloadReader(Encoding.UTF8.GetBytes("é€😀\0")).ReadCString());
    [Fact] public void ReadCString_TwoInARow_ReadsBoth() { PgPayloadReader reader = new(Encoding.UTF8.GetBytes("a\0b\0")); Assert.Equal("a", reader.ReadCString()); Assert.Equal("b", reader.ReadCString()); }

    [Fact] public void ReadRemainingAsString_ReturnsEverythingLeft() { PgPayloadReader reader = new(Encoding.UTF8.GetBytes("xyz")); reader.ReadByte(); Assert.Equal("yz", reader.ReadRemainingAsString()); Assert.Equal(0, reader.Remaining); }
    [Fact] public void ReadRemainingAsString_Empty_ReturnsEmptyString() => Assert.Equal(string.Empty, new PgPayloadReader([]).ReadRemainingAsString());
    [Fact] public void ReadRemainingAsString_InvalidUtf8_Throws() => Assert.Throws<PgProtocolException>(() => new PgPayloadReader([0xC3]).ReadRemainingAsString());
    [Fact] public void ReadRemainingAsString_KeepsEmbeddedNuls() => Assert.Equal("a\0b", new PgPayloadReader(Encoding.UTF8.GetBytes("a\0b")).ReadRemainingAsString());
    [Fact] public void ReadRemainingAsString_SecondCallIsEmpty() { PgPayloadReader reader = new(Encoding.UTF8.GetBytes("abc")); reader.ReadRemainingAsString(); Assert.Equal(string.Empty, reader.ReadRemainingAsString()); }
}

public sealed class PgFramingTests
{
    private static MemoryStream Stream(params byte[] bytes) => new(bytes);

    [Fact]
    public async Task ReadMessageAsync_ReadsTypeAndPayload()
    {
        BackendMessage message = await PgFraming.ReadMessageAsync(Stream((byte)'Z', 0, 0, 0, 5, (byte)'I'), CancellationToken.None);
        Assert.Equal((byte)'Z', message.Type);
        Assert.Equal(new byte[] { (byte)'I' }, message.Payload);
    }

    [Fact]
    public async Task ReadMessageAsync_LengthFourMeansEmptyPayload()
    {
        BackendMessage message = await PgFraming.ReadMessageAsync(Stream((byte)'1', 0, 0, 0, 4), CancellationToken.None);
        Assert.Empty(message.Payload);
    }

    [Fact]
    public async Task ReadMessageAsync_ConsumesExactlyOneMessage()
    {
        MemoryStream stream = Stream((byte)'1', 0, 0, 0, 4, (byte)'2', 0, 0, 0, 4);
        await PgFraming.ReadMessageAsync(stream, CancellationToken.None);
        BackendMessage second = await PgFraming.ReadMessageAsync(stream, CancellationToken.None);
        Assert.Equal((byte)'2', second.Type);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(-1)]
    public async Task ReadMessageAsync_LengthBelowFour_Throws(int length)
    {
        byte[] header = [(byte)'X', (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length];
        await Assert.ThrowsAsync<PgProtocolException>(() => PgFraming.ReadMessageAsync(Stream(header), CancellationToken.None));
    }

    [Fact] public async Task ReadMessageAsync_LengthAboveTheMaximum_ThrowsBeforeAllocating() => await Assert.ThrowsAsync<PgProtocolException>(() => PgFraming.ReadMessageAsync(Stream((byte)'D', 0x7F, 0xFF, 0xFF, 0xFF), CancellationToken.None));
    [Fact] public async Task ReadMessageAsync_TruncatedHeader_Throws() => await Assert.ThrowsAsync<PgProtocolException>(() => PgFraming.ReadMessageAsync(Stream((byte)'Z', 0, 0), CancellationToken.None));
    [Fact] public async Task ReadMessageAsync_TruncatedPayload_Throws() => await Assert.ThrowsAsync<PgProtocolException>(() => PgFraming.ReadMessageAsync(Stream((byte)'D', 0, 0, 0, 10, 1, 2), CancellationToken.None));
    [Fact] public async Task ReadMessageAsync_EmptyStream_Throws() => await Assert.ThrowsAsync<PgProtocolException>(() => PgFraming.ReadMessageAsync(Stream(), CancellationToken.None));

    [Fact]
    public void ParseErrorFields_MapsEachCodeToItsText()
    {
        byte[] payload = Encoding.UTF8.GetBytes("SERROR\0C23505\0Mduplicate key\0nux_users\0\0");
        Dictionary<char, string> fields = PgFraming.ParseErrorFields(payload);
        Assert.Equal("ERROR", fields['S']);
        Assert.Equal("23505", fields['C']);
        Assert.Equal("duplicate key", fields['M']);
        Assert.Equal("ux_users", fields['n']);
    }

    [Fact] public void ParseErrorFields_OnlyTerminator_ReturnsNothing() => Assert.Empty(PgFraming.ParseErrorFields([0]));
    [Fact] public void ParseErrorFields_MissingFinalTerminator_StillParsesTheFields() => Assert.Equal("x", PgFraming.ParseErrorFields(Encoding.UTF8.GetBytes("Mx\0"))['M']);
    [Fact] public void ParseErrorFields_UnterminatedValue_Throws() => Assert.Throws<PgProtocolException>(() => PgFraming.ParseErrorFields(Encoding.UTF8.GetBytes("Mabc")));
    [Fact] public void ParseErrorFields_DuplicateCode_KeepsTheLast() => Assert.Equal("second", PgFraming.ParseErrorFields(Encoding.UTF8.GetBytes("Mfirst\0Msecond\0\0"))['M']);
}
