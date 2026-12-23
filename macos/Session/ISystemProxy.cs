namespace HiProx.PhaseOne;

public interface ISystemProxy
{
    Task SetAsync(int port);
    Task RestoreAsync();
}
