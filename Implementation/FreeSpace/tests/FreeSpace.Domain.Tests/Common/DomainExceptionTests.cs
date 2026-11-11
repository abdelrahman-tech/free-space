using FreeSpace.Domain.Common;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests;

public sealed class DomainExceptionTests
{
    // ---- DomainException -------------------------------------------------------------------------------------------
    [Fact] public void DomainException_KeepsMessage() => Assert.Equal("boom", new DomainException("boom").Message);
    [Fact] public void DomainException_KeepsInnerException()
    {
        InvalidOperationException inner = new("inner");
        Assert.Same(inner, new DomainException("outer", inner).InnerException);
    }
    [Fact] public void DomainException_IsAnException() => Assert.True(new DomainException("x") is Exception);
    [Fact] public void DomainException_HasNoInnerExceptionByDefault() => Assert.Null(new DomainException("x").InnerException);
    [Fact] public void DomainException_CanBeThrownAndCaughtAsBaseType()
        => Assert.Equal("caught", Assert.Throws<DomainException>(() => throw new DomainException("caught")).Message);

    // ---- DomainValidationException ---------------------------------------------------------------------------------
    [Fact] public void DomainValidationException_ExposesParameterName() => Assert.Equal("email", new DomainValidationException("email", "bad").ParameterName);
    [Fact] public void DomainValidationException_KeepsMessage() => Assert.Equal("bad", new DomainValidationException("email", "bad").Message);
    [Fact] public void DomainValidationException_IsADomainException() => Assert.True(new DomainValidationException("p", "m") is DomainException);
    [Fact] public void DomainValidationException_IsNotAnInvalidStateException() => Assert.False(typeof(InvalidStateException).IsAssignableFrom(typeof(DomainValidationException)));
    [Fact] public void DomainValidationException_AllowsEmptyParameterName() => Assert.Equal("", new DomainValidationException("", "m").ParameterName);

    // ---- InvalidStateException -------------------------------------------------------------------------------------
    [Fact] public void InvalidStateException_KeepsMessage() => Assert.Equal("closed", new InvalidStateException("closed").Message);
    [Fact] public void InvalidStateException_IsADomainException() => Assert.True(new InvalidStateException("x") is DomainException);
    [Fact] public void InvalidStateException_IsNotAValidationException() => Assert.False(typeof(DomainValidationException).IsAssignableFrom(typeof(InvalidStateException)));
    [Fact] public void InvalidStateException_CanBeSubclassed() => Assert.True(new RoomNotAvailableException(Guid.NewGuid()) is InvalidStateException);
    [Fact] public void InvalidStateException_ThrownInstanceKeepsExactType()
        => Assert.Equal("state", Assert.Throws<InvalidStateException>(() => throw new InvalidStateException("state")).Message);

    // ---- RoomNotAvailableException ---------------------------------------------------------------------------------
    [Fact]
    public void RoomNotAvailableException_ExposesRoomId()
    {
        Guid roomId = Guid.NewGuid();
        Assert.Equal(roomId, new RoomNotAvailableException(roomId).RoomId);
    }

    [Fact]
    public void RoomNotAvailableException_MessageContainsRoomId()
    {
        Guid roomId = Guid.NewGuid();
        Assert.Contains(roomId.ToString(), new RoomNotAvailableException(roomId).Message);
    }

    [Fact] public void RoomNotAvailableException_IsADomainException() => Assert.True(new RoomNotAvailableException(Guid.NewGuid()) is DomainException);
    [Fact] public void RoomNotAvailableException_MessageSaysOccupied() => Assert.Contains("occupied", new RoomNotAvailableException(Guid.NewGuid()).Message);
    [Fact] public void RoomNotAvailableException_AcceptsEmptyGuidWithoutThrowing() => Assert.Equal(Guid.Empty, new RoomNotAvailableException(Guid.Empty).RoomId);
}
