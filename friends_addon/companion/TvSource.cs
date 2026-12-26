// SPDX-License-Identifier: GPL-3.0-or-later
// What can be on the big screen of an arena (Tv.cs): one of these for each channel.
#nullable enable
namespace OpenSmash.Launcher
{
    /// <summary>a whole picture: rows of BGRA from the top, without gaps. Whoever hands it out does not write into it again.
    /// Serial: another number for another picture</summary>
    sealed record TvPicture(byte[] Bgra, int Wide, int High, int Serial);

    interface ITvSource
    {
        /// <summary>the channel's name, a word or two</summary>
        string Name { get; }
        /// <summary>the newest one, null: none yet. Asked from a thread of the TV's, up to 30 times a second; it must not wait</summary>
        TvPicture? Newest { get; }
        /// <summary>it is seen from now on / not any more: then nothing of it runs. On the window's thread; twice is no fault</summary>
        void Start();
        void Stop();
        /// <summary>0 to 100, as it is to be heard: the TV has made it quieter than the voices already</summary>
        int Volume { get; set; }
        /// <summary>it makes a sound now that stands for music, and goes on without its pictures</summary>
        bool Plays => false;
        /// <summary>it comes over the line from a friend: only one of those at a time</summary>
        bool Line => false;
    }
}
