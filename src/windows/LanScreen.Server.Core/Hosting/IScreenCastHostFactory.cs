namespace LanScreen.Server.Core.Hosting;

public interface IScreenCastHostFactory
{
    IScreenCastHost Create(string pairCode);
}
