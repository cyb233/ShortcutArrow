using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;

namespace ShortcutArrow
{
    internal static class Elevation
    {
        private const int ErrorAccessDenied = 5;

        /// <summary>验证参数和管理员身份，再用收到的 ICO 更新系统设置。</summary>
        internal static Result RunWorker(string[] arguments)
        {
            Mode mode;
            Guid nonce;
            if ((arguments.Length != 3 && arguments.Length != 4) || arguments[0] != "--change" || !Enum.TryParse(arguments[1], out mode) ||
                !Enum.IsDefined(typeof(Mode), mode) || !Guid.TryParseExact(arguments[2], "N", out nonce)) return Result.SystemError;
            bool rebuildShortcut = arguments.Length == 4;
            if (rebuildShortcut && (mode != Mode.Restore || arguments[3] != "--rebuild-shortcut")) return Result.SystemError;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return Result.Denied;
            try
            {
                byte[] icon = mode == Mode.Restore ? null : ReceiveIcon(nonce);
                return ShellSettings.ChangeMachine(mode, icon, rebuildShortcut);
            }
            catch (UnauthorizedAccessException) { return Result.Denied; }
            catch (SecurityException) { return Result.Denied; }
            catch (Win32Exception error) { return error.NativeErrorCode == ErrorAccessDenied ? Result.Denied : Result.SystemError; }
            catch (Exception) { return Result.SystemError; }
        }

        /// <summary>通过 UAC 启动同一个程序，等待管理员进程返回结果。</summary>
        internal static Result Request(Mode mode, byte[] icon, bool rebuildShortcut = false)
        {
            if (rebuildShortcut && mode != Mode.Restore) return Result.SystemError;
            Guid nonce = Guid.NewGuid();
            using (NamedPipeServerStream server = icon == null ? null : OpenPipe(nonce))
            using (Process process = Process.Start(new ProcessStartInfo
            {
                FileName = Assembly.GetExecutingAssembly().Location,
                Arguments = "--change " + mode + " " + nonce.ToString("N") + (rebuildShortcut ? " --rebuild-shortcut" : string.Empty),
                UseShellExecute = true,
                Verb = "runas"
            }))
            {
                if (process == null) return Result.SystemError;
                Task send = server == null ? null : SendIconAsync(server, icon);
                if (!process.WaitForExit(30000)) return Result.Busy;
                Result result = (Result)process.ExitCode;
                if (result == Result.Success && send != null) send.GetAwaiter().GetResult();
                return result;
            }
        }

        /// <summary>创建一次性管道，允许当前用户以及 UAC 选用的管理员账户连接。</summary>
        private static NamedPipeServerStream OpenPipe(Guid nonce)
        {
            PipeSecurity access = new PipeSecurity();
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                access.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            access.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));
            return new NamedPipeServerStream(PipeName(nonce), PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 0, 16 * 1024, access);
        }

        /// <summary>从本次请求的随机标识生成双方共用的管道名。</summary>
        private static string PipeName(Guid nonce)
        {
            return "ShortcutArrow-" + nonce.ToString("N");
        }

        /// <summary>先发送字节数，再发送已生成的 ICO。管理员进程无需读取原图片。</summary>
        private static async Task SendIconAsync(NamedPipeServerStream server, byte[] icon)
        {
            await Task.Factory.FromAsync(server.BeginWaitForConnection, server.EndWaitForConnection, null).ConfigureAwait(false);
            byte[] header = BitConverter.GetBytes(icon.Length);
            await server.WriteAsync(header, 0, header.Length).ConfigureAwait(false);
            await server.WriteAsync(icon, 0, icon.Length).ConfigureAwait(false);
        }

        /// <summary>给连接和读取分别设置超时，避免管理员进程一直等待。</summary>
        private static byte[] ReceiveIcon(Guid nonce)
        {
            using (NamedPipeClientStream client = new NamedPipeClientStream(".", PipeName(nonce), PipeDirection.In,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
            {
                client.Connect(4000);
                Task<byte[]> read = ReadPacketAsync(client);
                if (!read.Wait(10000)) throw new TimeoutException();
                return read.Result;
            }
        }

        /// <summary>验证消息长度后分配缓冲区，再读取完整的 ICO。</summary>
        private static async Task<byte[]> ReadPacketAsync(Stream client)
        {
            byte[] header = new byte[4];
            await ReadExactlyAsync(client, header).ConfigureAwait(false);
            int size = BitConverter.ToInt32(header, 0);
            if (size < 1 || size > OverlayIcon.MaxIconBytes) throw new InvalidDataException();
            byte[] data = new byte[size];
            await ReadExactlyAsync(client, data).ConfigureAwait(false);
            return data;
        }

        /// <summary>处理管道的短读，连接提前关闭时报告消息不完整。</summary>
        private static async Task ReadExactlyAsync(Stream client, byte[] data)
        {
            for (int offset = 0; offset < data.Length;)
            {
                int read = await client.ReadAsync(data, offset, data.Length - offset).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                offset += read;
            }
        }
    }
}
