namespace Nikke.OneClick;

/// <summary>The parts of Windows a switch touches. Tests replace this with a fake.</summary>
internal interface IMachine
{
    string ReadHosts();
    void WriteHosts(string text);
    bool CaInstalled();
    void InstallCa();
    void RemoveCa();
    string[] RunningClient();
    void StopHelpers();
    string[] Resolve(string domain);
    Task CheckRoute();
}
