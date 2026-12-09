// Hosted CI test input only. Not part of the application footprint. No playback or other-app controls.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <chrono>
#include <cstdio>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Media.h>
#include <winrt/Windows.Media.Playback.h>
int wmain(int argc, wchar_t** argv) {
    wchar_t runner[64]{};
    if (!GetEnvironmentVariableW(L"GITHUB_ACTIONS",runner,64) || lstrcmpW(runner,L"true") != 0 || argc != 2)
        return 2;
    int code = 0;
    try {
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        {
            using namespace winrt::Windows::Media;
            Playback::MediaPlayer player;
            player.CommandManager().IsEnabled(false);
            auto controls = player.SystemMediaTransportControls();
            controls.IsEnabled(true);
            controls.IsPlayEnabled(true);
            controls.IsPauseEnabled(true);
            auto updater = controls.DisplayUpdater();
            updater.Type(MediaPlaybackType::Music);
            updater.MusicProperties().Title(argv[1]);
            updater.MusicProperties().Artist(L"Synthetic Windows QA fixture");
            updater.Update();
            controls.PlaybackStatus(MediaPlaybackStatus::Playing);
            SystemMediaTransportControlsTimelineProperties timeline;
            timeline.StartTime(std::chrono::seconds(0));
            timeline.MinSeekTime(std::chrono::seconds(0));
            timeline.Position(std::chrono::seconds(5));
            timeline.MaxSeekTime(std::chrono::seconds(75));
            timeline.EndTime(std::chrono::seconds(75));
            controls.UpdateTimelineProperties(timeline);
            fputs("SYNTHETIC_SESSION_READY\n", stdout);
            fflush(stdout);
            Sleep(25000);
            controls.IsEnabled(false);
            player.Close();
        }
        winrt::uninit_apartment();
    } catch (winrt::hresult_error const& e) {
        fprintf(stderr,"synthetic fixture failed hresult=0x%08X\n",static_cast<unsigned>(e.code().value));
        code = 3;
    }
    return code;
}
