namespace HiProx.PhaseOne;

public interface ISystemProxy
{
    Task SetAsync(int port);
    Task SetAsync(int port, bool allowServiceApproval) => SetAsync(port);
    Task RestoreAsync();
    bool Owns(int port) => true;
}
