using System;
using System.Diagnostics;

public partial class PlayerForm {
    enum TrackLyricsAction { None, Show, Retry, Reconnect, Cookie, OpenPage }

    sealed class TrackLyricsRetry {
        internal readonly TrackMedia Previous;
        internal readonly int PageRevision, OnlineRevision;
        internal readonly bool Page, Online;
        internal readonly Stopwatch Elapsed=Stopwatch.StartNew();
        internal bool Failed;

        internal TrackLyricsRetry(TrackMedia previous,int pageRevision,int onlineRevision,bool page,bool online) {
            Previous=previous;PageRevision=pageRevision;OnlineRevision=onlineRevision;Page=page;Online=online;
        }
    }

    string lyricsContextSong;
    string requestedTimingSong;
    int timingDispatch;

    // One request per selection after checking on-disk timing. Never extract
    // authentication data, or forward the library grant to the web player.
    async void RequestCurrentTiming(string songId,bool retry=false) {
        if(closing||songId==null||(!retry&&requestedTimingSong==songId)||!initialized||
            settings.officialLyricsConsent!=true||!settings.lyricsEnabled||web.CoreWebView2==null||
            !IsSunoDocument(web.Source)||CurrentLyricsSongId()!=songId)return;
        requestedTimingSong=songId;
        int dispatch=++timingDispatch;
        try {
            string result=await web.CoreWebView2.ExecuteScriptAsync(
                "window.SunoMiniMedia?.requestTiming("+json.Serialize(songId)+")");
            if(result!="true"&&dispatch==timingDispatch&&!closing)
                System.Diagnostics.Trace.WriteLine("Suno timing was not requested for the current page.");
        } catch(Exception) {System.Diagnostics.Trace.WriteLine("Suno timing request unavailable.");}
    }
    async void CancelCurrentTiming() {
        if(requestedTimingSong==null)return;
        requestedTimingSong=null;
        timingDispatch++;
        if(closing||!initialized||web.CoreWebView2==null||!IsSunoDocument(web.Source))return;
        try {await web.CoreWebView2.ExecuteScriptAsync("window.SunoMiniMedia?.cancelTiming()");}
        catch(Exception) {System.Diagnostics.Trace.WriteLine("Suno timing page was already closed.");}
    }
    readonly Stopwatch lyricsContextElapsed=new Stopwatch();
    TrackMedia currentLyricsMedia;
    TrackLyricsRetry currentLyricsRetry;
    TrackLyricsAction currentLyricsAction;
    bool currentLyricsChecking;
    string currentLyricsConnectionStatus;

    bool ShowLyricsTrackAction { get {return currentLyricsAction!=TrackLyricsAction.None;} }
    bool CurrentSongHasTimedLyrics {
        get {return lyricsContextSong!=null&&CurrentLyricsSongId()==lyricsContextSong&&HasTimedLyrics(currentLyricsMedia);}
    }
    bool CurrentLyricsConnectionNeedsAttention {
        get {
            return (lyricsAuthorization.HasStoredGrant&&!lyricsAuthorization.IsConnected)||
                lyricsContextSong!=null&&CurrentLyricsSongId()==lyricsContextSong&&
                (currentLyricsConnectionStatus=="unauthorized"||currentLyricsConnectionStatus=="insufficient-scope");
        }
    }

    static bool HasTimedLyrics(TrackMedia media) {
        return media!=null&&media.lyricsStatus=="ready"&&media.lines!=null&&media.lines.Length>0;
    }

    void ResetCurrentLyrics() {
        CancelCurrentTiming();
        if(lyricsContextSong!=null)localLyrics.Clear();
        lyricsContextSong=null;
        lyricsContextElapsed.Reset();
        currentLyricsMedia=null;
        currentLyricsRetry=null;
        currentLyricsChecking=false;
        currentLyricsConnectionStatus=null;
        connectedLyrics.Find(null);
    }

    Track WithCurrentTrackLyrics(Track track) {
        string songId=CurrentLyricsSongId();
        if(lyricsContextSong!=songId||settings.officialLyricsConsent!=true||!settings.lyricsEnabled)
            ResetCurrentLyrics();
        if(track==null) {
            FollowLyrics(null);
            return null;
        }

        var media=track.media;
        if(settings.officialLyricsConsent!=true) {
            if(media!=null) {
                media.lines=new LyricLine[0];
                media.lyricsStatus=media.lyricsSource=media.publicLyrics=null;
                media.lyricsHttpStatus=0;
                media.lyricsRevision=0;
            }
            return track;
        }
        if(media!=null&&media.id!=track.id)
            media=songId!=null&&String.Equals(media.id,songId,StringComparison.OrdinalIgnoreCase)?media.WithTrackId(track.id):null;
        if(!settings.lyricsEnabled||songId==null) {
            FollowLyrics(songId);
            return track.WithMedia(media);
        }

        if(lyricsContextSong==null)lyricsContextElapsed.Start();
        lyricsContextSong=songId;
        var local=localLyrics.Find(songId);
        bool pageTiming=HasTimedLyrics(media);
        // A distributed LRC fills missing timing. Keep live word timing if the page already supplied it.
        if(pageTiming&&local!=null&&local.Source==LocalLyricsStore.SharedLrcSource)local=null;
        bool fallback=localLyrics.HasChecked(songId)&&local==null&&!pageTiming;
        var retry=currentLyricsRetry;
        bool retrying=retry!=null&&!retry.Failed;
        bool connected=lyricsAuthorization.IsConnected&&(fallback||retrying&&retry.Online);
        var online=connectedLyrics.Find(connected?songId:null);
        currentLyricsConnectionStatus=connected?connectedLyrics.Status:null;
        bool background=fallback&&online==null||retrying&&retry.Page;
        if(fallback&&online==null)RequestCurrentTiming(songId);
        FollowLyrics(songId,background);
        string text=background&&lyricsReader!=null?lyricsReader.PublicLyricsFor(songId):null;

        if(retry!=null) {
            bool prompt=lyricsReader!=null&&lyricsReader.PromptFor(songId)!=OfficialLyricsReader.Prompt.None;
            if(prompt)retry.Elapsed.Stop();
            else retry.Elapsed.Start();
            bool freshTiming=local!=null||pageTiming&&media.lyricsRevision!=retry.PageRevision||
                connected&&online!=null&&connectedLyrics.RevisionFor(songId)!=retry.OnlineRevision;
            bool freshText=!String.IsNullOrEmpty(text)&&!HasTimedLyrics(retry.Previous);
            if(freshTiming||freshText) {
                currentLyricsRetry=retry=null;
                FollowLyrics(songId,fallback&&online==null);
            } else if(retrying&&!prompt&&(retry.Elapsed.ElapsedMilliseconds>=15000||
                (!retry.Page||lyricsReader==null||lyricsReader.LoadFailedFor(songId))&&currentLyricsConnectionStatus!="processing")) {
                retry.Failed=true;
                FollowLyrics(songId,fallback&&online==null);
            }
        }

        if(local!=null||online!=null&&!pageTiming)
            media=(media??new TrackMedia()).WithLocalLyrics(track.id,local!=null?local.Lines:online,local!=null?local.Source:"suno-mcp-live");
        else if(!pageTiming&&currentLyricsConnectionStatus!=null)
            media=(media??new TrackMedia()).WithConnectionStatus(track.id,currentLyricsConnectionStatus);

        if(!HasTimedLyrics(media)) {
            var previous=retry==null?null:retry.Previous;
            if(HasTimedLyrics(previous)) {
                media=(media??new TrackMedia()).WithLocalLyrics(track.id,previous.lines,previous.lyricsSource);
                media.lyricsHttpStatus=previous.lyricsHttpStatus;
            } else {
                if(String.IsNullOrEmpty(text)&&previous!=null)text=previous.publicLyrics;
                if(!String.IsNullOrEmpty(text)) {
                    media=(media??new TrackMedia()).WithTrackId(track.id);
                    media.publicLyrics=text;
                }
            }
        }

        currentLyricsMedia=media;
        currentLyricsChecking=!localLyrics.HasChecked(songId)||currentLyricsConnectionStatus=="processing"||
            background&&lyricsReader!=null&&lyricsReader.IsReadingFor(songId);
        return track.WithMedia(media);
    }

    void RefreshCurrentLyricsControls() {
        string songId=CurrentLyricsSongId();
        if(lyricsContextSong!=songId||settings.officialLyricsConsent!=true||!settings.lyricsEnabled)
            ResetCurrentLyrics();

        string state;
        TrackLyricsAction action=TrackLyricsAction.None;
        bool connected=lyricsAuthorization.IsConnected;
        var prompt=settings.lyricsEnabled&&songId!=null&&lyricsReader!=null?lyricsReader.PromptFor(songId):OfficialLyricsReader.Prompt.None;
        if(connectingLyrics)state="ブラウザーでSunoの接続を許可してください";
        else if(settings.officialLyricsConsent!=true)state="「歌詞同期」から歌詞の利用を設定";
        else if(prompt==OfficialLyricsReader.Prompt.Cookies) {
            state="SunoでCookie設定を選んでください";
            action=TrackLyricsAction.Cookie;
        } else if(prompt==OfficialLyricsReader.Prompt.GuestWelcome) {
            state="Sunoの案内を閉じると歌詞を表示できます";
            action=TrackLyricsAction.OpenPage;
        } else if(currentLyricsRetry!=null&&!currentLyricsRetry.Failed) {
            state="この曲の歌詞を再取得中…";
        } else if(CurrentLyricsConnectionNeedsAttention) {
            state=CurrentSongHasTimedLyrics?"歌詞同期済み・Sunoに要再接続":"Sunoへの再接続が必要です";
            action=TrackLyricsAction.Reconnect;
        } else if(songId==null)state=connected?"Suno接続済み・再生待ち":"再生待ち";
        else if(!settings.lyricsEnabled) {
            state=connected?"歌詞表示はOFF・Suno接続済み":"歌詞表示はOFF";
            action=TrackLyricsAction.Show;
        } else {
            bool hasTiming=CurrentSongHasTimedLyrics;
            bool hasText=currentLyricsMedia!=null&&!String.IsNullOrEmpty(currentLyricsMedia.publicLyrics);
            bool failed=currentLyricsRetry!=null&&currentLyricsRetry.Failed;
            if(hasTiming) {
                state=failed?"再取得できませんでした。同期歌詞を表示中":"歌詞同期済み";
                if(currentLyricsMedia.lyricsSource!=LocalLyricsStore.LrcSource&&currentLyricsMedia.lyricsSource!=LocalLyricsStore.McpSource&&
                    currentLyricsMedia.lyricsSource!=LocalLyricsStore.SharedLrcSource)
                    action=TrackLyricsAction.Retry;
            } else if(hasText) {
                state=failed?"再取得できませんでした。歌詞を全文表示中":"歌詞を全文表示中・時刻情報なし";
                action=TrackLyricsAction.Retry;
            } else if(currentLyricsConnectionStatus=="not-found"&&!currentLyricsChecking) {
                state="現在のSuno接続ではこの曲の同期時刻を取得できません";
                action=TrackLyricsAction.Retry;
            } else if(failed||currentLyricsConnectionStatus=="transient"||currentLyricsConnectionStatus=="error") {
                state="この曲の歌詞を取得できませんでした";
                action=TrackLyricsAction.Retry;
            } else if(currentLyricsChecking) {
                if(lyricsContextElapsed.ElapsedMilliseconds<12000)state="この曲の同期歌詞を取得中…";
                else {
                    state="歌詞の取得に時間がかかっています";
                    action=lyricsReader!=null?TrackLyricsAction.OpenPage:TrackLyricsAction.Retry;
                }
            }
            else {
                state="この曲の歌詞が見つかりませんでした";
                action=TrackLyricsAction.Retry;
            }
        }

        currentLyricsAction=action;
        lyricsTrackStatus.Text=state;
        string actionText=action==TrackLyricsAction.Show?"歌詞を表示":action==TrackLyricsAction.Reconnect?"再接続":
            action==TrackLyricsAction.Retry?"この曲の歌詞を再取得":action==TrackLyricsAction.Cookie?"Cookie設定を開く":
            action==TrackLyricsAction.OpenPage?"公式画面を開く":"";
        if(lyricsTrackAction.Text!=actionText) {
            lyricsTrackAction.Text=actionText;
            lyricsTrackAction.AccessibleName=actionText;
            tips.SetToolTip(lyricsTrackAction,actionText);
        }
        lyricsTrackAction.Enabled=ShowLyricsTrackAction;
        lyricsTrackAction.Visible=ShowLyricsTrackAction&&!sunoTabSelected;
    }

    async void RetryCurrentLyrics() {
        string songId=CurrentLyricsSongId();
        if(closing||settings.officialLyricsConsent!=true)return;
        if(currentLyricsAction==TrackLyricsAction.Reconnect) {
            if(CurrentLyricsConnectionNeedsAttention)await EditLyricsConsent();
            return;
        }
        if(songId==null)return;
        if(currentLyricsAction==TrackLyricsAction.Show) {
            if(!settings.lyricsEnabled)ToggleLyrics();
            return;
        }
        if(!settings.lyricsEnabled||lyricsContextSong!=songId)return;
        if(currentLyricsAction==TrackLyricsAction.Cookie||currentLyricsAction==TrackLyricsAction.OpenPage) {
            if(lyricsReader!=null&&(currentLyricsAction!=TrackLyricsAction.Cookie||
                lyricsReader.PromptFor(songId)==OfficialLyricsReader.Prompt.Cookies)) {
                lyricsReader.ShowPublicPage(songId,LyricsPageOwner);
            }
            return;
        }
        if(currentLyricsAction!=TrackLyricsAction.Retry)return;

        bool online=lyricsAuthorization.IsConnected&&(!HasTimedLyrics(currentLyricsMedia)||currentLyricsMedia.lyricsSource=="suno-mcp-live");
        bool page=playbackEnvironment!=null&&(!online||!HasTimedLyrics(currentLyricsMedia));
        var media=current.track.media;
        int pageRevision=media!=null&&String.Equals(media.id,songId,StringComparison.OrdinalIgnoreCase)?media.lyricsRevision:0;
        currentLyricsRetry=new TrackLyricsRetry(currentLyricsMedia==null?null:currentLyricsMedia.WithTrackId(current.track.id),
            pageRevision,connectedLyrics.RevisionFor(songId),page,online);
        if(online)connectedLyrics.Retry(songId);
        if(page)RequestCurrentTiming(songId,true);
        if(page) {
            if(lyricsReader==null)FollowLyrics(songId,true);
            else lyricsReader.RetryBackground(songId);
        }
        Render();
    }
}
