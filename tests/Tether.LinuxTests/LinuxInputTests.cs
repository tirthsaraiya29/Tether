using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;
using Tether.LinuxDaemon.Input;
using Tether.Shared.Logging;
using Xunit;
namespace Tether.LinuxTests;
public class LinuxInputTests
{
    private readonly ITetherLogger _logger = new SerilogTetherLogger();
    [Fact]
    public void TestVkToLinuxKeyMapping()
    {
        Assert.Equal(14, LinuxUinputInjector.MapVkToLinuxKey(0x08)); 
        Assert.Equal(28, LinuxUinputInjector.MapVkToLinuxKey(0x0D)); 
        Assert.Equal(1, LinuxUinputInjector.MapVkToLinuxKey(0x1B));  
        Assert.Equal(57, LinuxUinputInjector.MapVkToLinuxKey(0x20)); 
        Assert.Equal(30, LinuxUinputInjector.MapVkToLinuxKey(0x41)); 
        Assert.Equal(11, LinuxUinputInjector.MapVkToLinuxKey(0x30)); 
        Assert.Equal(59, LinuxUinputInjector.MapVkToLinuxKey(0x70)); 
    }
    [Fact]
    public void TestCharToLinuxKeyMapping()
    {
        var (kLower, sLower) = LinuxUinputInjector.MapCharToLinuxKey('a');
        Assert.Equal(30, kLower);
        Assert.False(sLower);
        var (kUpper, sUpper) = LinuxUinputInjector.MapCharToLinuxKey('A');
        Assert.Equal(30, kUpper);
        Assert.True(sUpper);
        var (kExcl, sExcl) = LinuxUinputInjector.MapCharToLinuxKey('!');
        Assert.Equal(2, kExcl);
        Assert.True(sExcl);
        var (kSpace, sSpace) = LinuxUinputInjector.MapCharToLinuxKey(' ');
        Assert.Equal(57, kSpace);
        Assert.False(sSpace);
    }
    [Fact]
    public void TestRelativeMoveDispatched()
    {
        using var injector = new LinuxUinputInjector(_logger);
        var events = new List<(ushort type, ushort code, int val)>();
        injector.OnEventInjected = (t, c, v) => events.Add((t, c, v));
        byte[] frame = new byte[6];
        frame[0] = LinuxUinputInjector.PacketTypeInputEvent;
        frame[1] = LinuxUinputInjector.SubtypeRelativeMove;
        BinaryPrimitives.WriteInt16BigEndian(frame.AsSpan(2, 2), 10);
        BinaryPrimitives.WriteInt16BigEndian(frame.AsSpan(4, 2), -5);
        injector.DispatchFrame(frame);
        Assert.Contains(events, e => e.type == 2 && e.code == 0 && e.val == 10);
        Assert.Contains(events, e => e.type == 2 && e.code == 1 && e.val == -5);
        Assert.Contains(events, e => e.type == 0 && e.code == 0 && e.val == 0);
    }
    [Fact]
    public void TestButtonStateAndReleaseAllHeld()
    {
        using var injector = new LinuxUinputInjector(_logger);
        var events = new List<(ushort type, ushort code, int val)>();
        injector.OnEventInjected = (t, c, v) => events.Add((t, c, v));
        byte[] frame = new byte[]
        {
            LinuxUinputInjector.PacketTypeInputEvent,
            LinuxUinputInjector.SubtypeButtonState,
            LinuxUinputInjector.MouseButtonLeft,
            LinuxUinputInjector.ButtonStateDown
        };
        injector.DispatchFrame(frame);
        Assert.Contains(events, e => e.type == 1 && e.code == 272 && e.val == 1);
        events.Clear();
        injector.ReleaseAllHeld();
        Assert.Contains(events, e => e.type == 1 && e.code == 272 && e.val == 0);
    }
    [Fact]
    public void TestScrollDelta()
    {
        using var injector = new LinuxUinputInjector(_logger);
        var events = new List<(ushort type, ushort code, int val)>();
        injector.OnEventInjected = (t, c, v) => events.Add((t, c, v));
        byte[] frame = new byte[4];
        frame[0] = LinuxUinputInjector.PacketTypeInputEvent;
        frame[1] = LinuxUinputInjector.SubtypeScrollDelta;
        BinaryPrimitives.WriteInt16BigEndian(frame.AsSpan(2, 2), 120); 
        injector.DispatchFrame(frame);
        Assert.Contains(events, e => e.type == 2 && e.code == 8 && e.val == 1);
    }
    [Fact]
    public void TestVirtualKeyAndUnicodeChar()
    {
        using var injector = new LinuxUinputInjector(_logger);
        var events = new List<(ushort type, ushort code, int val)>();
        injector.OnEventInjected = (t, c, v) => events.Add((t, c, v));
        byte[] vkFrame = new byte[5];
        vkFrame[0] = LinuxUinputInjector.PacketTypeInputEvent;
        vkFrame[1] = LinuxUinputInjector.SubtypeVirtualKey;
        BinaryPrimitives.WriteUInt16BigEndian(vkFrame.AsSpan(2, 2), 0x0D);
        vkFrame[4] = LinuxUinputInjector.KeyStateDown;
        injector.DispatchFrame(vkFrame);
        Assert.Contains(events, e => e.type == 1 && e.code == 28 && e.val == 1); 
        events.Clear();
        byte[] uniFrame = new byte[4];
        uniFrame[0] = LinuxUinputInjector.PacketTypeInputEvent;
        uniFrame[1] = LinuxUinputInjector.SubtypeUnicodeChar;
        BinaryPrimitives.WriteUInt16BigEndian(uniFrame.AsSpan(2, 2), (ushort)'!');
        injector.DispatchFrame(uniFrame);
        Assert.Contains(events, e => e.type == 1 && e.code == 42 && e.val == 1); 
        Assert.Contains(events, e => e.type == 1 && e.code == 2 && e.val == 1);  
        Assert.Contains(events, e => e.type == 1 && e.code == 2 && e.val == 0);  
        Assert.Contains(events, e => e.type == 1 && e.code == 42 && e.val == 0); 
    }
    [Fact]
    public void TestAsyncEnqueueWorker()
    {
        using var injector = new LinuxUinputInjector(_logger);
        var events = new List<(ushort type, ushort code, int val)>();
        injector.OnEventInjected = (t, c, v) => { lock (events) events.Add((t, c, v)); };
        byte[] frame = new byte[6];
        frame[0] = LinuxUinputInjector.PacketTypeInputEvent;
        frame[1] = LinuxUinputInjector.SubtypeRelativeMove;
        BinaryPrimitives.WriteInt16BigEndian(frame.AsSpan(2, 2), 25);
        BinaryPrimitives.WriteInt16BigEndian(frame.AsSpan(4, 2), 30);
        bool handled = injector.Handle(frame);
        Assert.True(handled);
        int attempts = 0;
        while (attempts < 50)
        {
            lock (events)
            {
                if (events.Count >= 3) break;
            }
            Thread.Sleep(10);
            attempts++;
        }
        lock (events)
        {
            Assert.Contains(events, e => e.type == 2 && e.code == 0 && e.val == 25);
            Assert.Contains(events, e => e.type == 2 && e.code == 1 && e.val == 30);
        }
    }
}
