using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;

// The production client allows plain HTTP on loopback only. This test fixture joins its local
// socket to the disposable installation on the Hyper-V Default Switch for the duration of a run.
public sealed class QaApiRelay : IDisposable
{
    private readonly TcpListener listener;
    private readonly IPEndPoint destination;
    private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
    private bool closing;
    public string Origin { get; private set; }

    public QaApiRelay(string host, int port) : this(IPAddress.Loopback, IPAddress.Parse(host), port) {}

    public QaApiRelay(IPAddress localAddress, IPAddress remoteAddress, int remotePort) {
        listener = new TcpListener(localAddress, 0);
        destination = new IPEndPoint(remoteAddress, remotePort);
        listener.Start();
        Origin = "http://" + localAddress + ":" + ((IPEndPoint)listener.LocalEndpoint).Port;
        Accept();
    }
    private async void Accept() {
        try {
            while (true) {
                var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                Forward(client);
            }
        } catch (ObjectDisposedException) {} catch (SocketException) {} catch (InvalidOperationException) {}
    }
    private async void Forward(TcpClient local) {
        using (local) using (var remote = new TcpClient()) {
            lock (clients) {
                if (closing) return;
                clients.Add(local);
                clients.Add(remote);
            }
            try {
                await remote.ConnectAsync(destination.Address, destination.Port).ConfigureAwait(false);
                var a = local.GetStream();
                var b = remote.GetStream();
                var sent = a.CopyToAsync(b);
                var received = b.CopyToAsync(a);
                await Task.WhenAny(sent, received).ConfigureAwait(false);
                local.Close();
                remote.Close();
                await Task.WhenAll(sent, received).ConfigureAwait(false);
            } catch (IOException) {} catch (SocketException) {} catch (ObjectDisposedException) {}
            finally { lock (clients) { clients.Remove(local); clients.Remove(remote); } }
        }
    }
    public void Dispose() {
        lock (clients) {
            closing = true;
            listener.Stop();
            foreach (var client in clients) client.Close();
        }
    }
}
