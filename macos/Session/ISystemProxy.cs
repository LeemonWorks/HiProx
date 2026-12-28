namespace HiProx.PhaseOne;

public interface ISystemProxy
{
    Task SetAsync(int port);
    Task RestoreAsync();
    bool Owns(int port) => true;
}
