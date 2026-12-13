using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

public partial class PlayerForm {
    bool connectingLyrics;
    void RefreshLyricsSettingsButton() {
        bool synced=settings.officialLyricsConsent==true&&settings.lyricsEnabled&&CurrentSongHasTimedLyrics;
        string label=synced?"歌詞同期済み":"歌詞同期";
        string detail=settings.officialLyricsConsent!=true?"歌詞の利用方法を選べます。":
            !settings.lyricsEnabled?"歌詞表示はオフです。":
            synced?"再生中の曲の同期歌詞を表示できます。":"再生中の曲の同期歌詞はまだありません。";
        lyricsSettings.Enabled=!connectingLyrics;
        if(lyricsSettings.Text==label&&lyricsSettings.AccessibleDescription==detail)return;
        lyricsSettings.Text=label;lyricsSettings.AccessibleName=label;
        lyricsSettings.AccessibleDescription=detail;
        tips.SetToolTip(lyricsSettings,detail+" クリックで設定を開きます。");
    }
    async Task RequestLyricsDisplayToggle() {
        if(closing)return;
        if(settings.officialLyricsConsent==true) {ToggleLyrics();return;}
        RefreshModeControls();
        if(lyricsSettingsOpen)return;
        lyricsSettingsOpen=true;
        try {await ShowLyricsConsentDialogForDisplay(true);}
        finally {lyricsSettingsOpen=false;if(!closing)RefreshModeControls();}
    }
    Task ShowLyricsConsentDialog() {return ShowLyricsConsentDialogForDisplay(false);}
    async Task ShowLyricsConsentDialogForDisplay(bool enableDisplay) {
        using(var dialog=new Form()) {
            dialog.Text="歌詞同期の設定";dialog.Icon=Icon;dialog.Font=new Font("Yu Gothic UI",10);
            dialog.StartPosition=FormStartPosition.CenterParent;dialog.FormBorderStyle=FormBorderStyle.FixedDialog;
            dialog.MinimizeBox=dialog.MaximizeBox=dialog.ShowInTaskbar=false;
            dialog.ClientSize=new Size(560,440);dialog.BackColor=background;dialog.ForeColor=ForeColor;
            var heading=new Label {Text="歌詞の使い方を選んでください",Bounds=new Rectangle(20,16,520,27)};
            var connect=new Button {Text=lyricsAuthorization.IsConnected&&!CurrentLyricsConnectionNeedsAttention?"接続済みのSunoで動く歌詞を使う":CurrentLyricsConnectionNeedsAttention?"Sunoに再接続して動く歌詞を使う":"Sunoに接続して動く歌詞を使う",DialogResult=DialogResult.OK,Bounds=new Rectangle(20,50,520,40)};
            var scope=new Label {Text="自分のアカウントで読める時刻付き歌詞もSunoから取得します。\r\nAPI利用、ライブラリ・プロフィールの読み取り、接続の維持を許可します。Sunoが求める場合は追加権限「visuals」も許可します。",Bounds=new Rectangle(28,96,505,88)};
            var local=new Button {Text=lyricsAuthorization.HasStoredGrant||lyricsAuthorization.IsConnected?"接続を解除して歌詞を表示する":"接続せずに歌詞を表示する",DialogResult=DialogResult.Yes,Bounds=new Rectangle(20,190,520,40)};
            var localNote=new Label {Text="選曲時に同期歌詞を自動で確認します。PCや同梱データに時刻がない曲は内蔵のSuno画面から問い合わせ、本文だけ届いたときは全文を表示します。",Bounds=new Rectangle(28,237,505,65)};
            var state=new Label {Text=CurrentLyricsConnectionNeedsAttention?"現在: Sunoへの再接続が必要です":lyricsAuthorization.IsConnected?(lyricsAuthorization.AllowsProviderVisuals?"現在: Suno接続済み（visuals を許可）":"現在: Suno接続済み"):
                lyricsAuthorization.HasStoredGrant?"現在: Sunoへの再接続が必要です":settings.officialLyricsConsent==true?"現在: Suno未接続で歌詞を利用":"カバーの歌詞表示は設定後に切り替えられます。",Bounds=new Rectangle(20,310,520,38),ForeColor=muted};
            if(!enableDisplay&&!settings.lyricsEnabled)state.Text+="  歌詞表示はOFFです。本体の「歌詞を表示」でオンにできます。";
            var close=new Button {Text="閉じる",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(20,388,110,34)};
            var deny=new Button {Text="許可しない",DialogResult=DialogResult.No,Bounds=new Rectangle(410,388,130,34)};
            dialog.Controls.AddRange(new Control[]{heading,connect,scope,local,localNote,state,close,deny});
            dialog.CancelButton=close;dialog.ActiveControl=close;
            IWin32Window owner=enableDisplay&&coverWindow!=null&&coverWindow.Visible&&!coverDocked?(IWin32Window)coverWindow:this;
            DialogResult choice=dialog.ShowDialog(owner);
            if(choice==DialogResult.Cancel)return;
            if(choice==DialogResult.No) {
                lyricsAuthorization.Disconnect();
                await ApplyLyricsConsent(false);
                return;
            }
            if(choice!=DialogResult.OK&&choice!=DialogResult.Yes)return;
            bool hadConnection=lyricsAuthorization.IsConnected;
            bool reconnect=CurrentLyricsConnectionNeedsAttention||(lyricsAuthorization.HasStoredGrant&&!hadConnection);
            if(choice==DialogResult.OK&&(!hadConnection||reconnect)) {
                connectingLyrics=true;
                RefreshModeControls();
                try {
                    bool granted=await lyricsAuthorization.ConnectAsync(windowLifetime.Token,true,reconnect);
                    if(closing)return;
                    if(!granted) {
                        string issue=lyricsAuthorization.LastConnectIssue;
                        string message=issue=="unexpected_scope"?"Sunoから想定外の権限が返ったため、接続を見送りました。":
                            "Sunoへの接続は完了していません。「歌詞同期」からやり直せます。";
                        MessageBox.Show(this,message,"歌詞同期の設定");
                        return;
                    }
                } catch(OperationCanceledException) {return;}
                  catch(Exception) {
                      if(!closing)MessageBox.Show(this,"Sunoに接続できませんでした。通信を確認し、「歌詞同期」からやり直してください。","歌詞同期の設定");
                      return;
                  } finally {
                      connectingLyrics=false;
                      if(!closing)RefreshModeControls();
                  }
                ResetCurrentLyrics();connectedLyrics.Clear();
            } else if(choice==DialogResult.Yes&&lyricsAuthorization.HasStoredGrant) {
                ResetCurrentLyrics();connectedLyrics.Clear();lyricsAuthorization.Disconnect();
            }
            bool turnOn=enableDisplay&&!settings.lyricsEnabled;
            if(turnOn){settings.lyricsEnabled=true;settingsVersion++;}
            if(settings.officialLyricsConsent!=true)await ApplyLyricsConsent(true);
            else {
                if(turnOn)Save();
                if(current!=null)Render();else RefreshModeControls();
            }
        }
    }
}
