import { useState } from "preact/hooks";
import { getLobbyRooms, isActionOk, loadModule, playNow, unloadModule } from "@digitoy/common/core";
import {
  Badge,
  CurrencyPill,
  LeaderboardDialog,
  openDialog,
  SettingsDialog,
} from "@digitoy/common/ui";
import { client, currentScreen, logout, onlineStats } from "../state/appState.js";

import bgGlow from "../../assets/lobby/UI_Bg_glow.png";
import cardBgGreen from "../../assets/lobby/card_bg_green.png";
import tableBgPrivate from "../../assets/lobby/tablebgPrivate.jpg";
import watchCollectIcon from "../../assets/lobby/Watch_Collect_Icon.png";
import icoCoin from "../../assets/lobby/ico_coin.png";
import btnGetCoins from "../../assets/lobby/btn_get_coins.png";
import icoGem from "../../assets/lobby/ico_gem.png";
import icoAddGem from "../../assets/lobby/ico_add_gem.png";
import icoSettings from "../../assets/lobby/ico_settings.png";
import miniTrophy from "../../assets/lobby/Mini_Trophy.png";
import miniLevelStar from "../../assets/lobby/Mini_Level_Star.png";
import cardClassicLogo from "../../assets/lobby/card_classic_logo.png";
import inviteGirl from "../../assets/lobby/Lobby_Invite_Girl.png";
import inviteCoins from "../../assets/lobby/Lobby_Invite_Coins.png";
import icoFriends from "../../assets/lobby/ico_friends.png";
import icoHowToPlay from "../../assets/lobby/ico_howtoplay.png";
import icoInbox from "../../assets/lobby/ico_inbox.png";
import icoDaily from "../../assets/lobby/ico_daily.png";
import icoVideo from "../../assets/lobby/ico_video.png";

function formatCommas(v: bigint): string {
  return v.toString().replace(/\B(?=(\d{3})+(?!\d))/g, ",");
}

export function LobbyScreen() {
  const player = client.model.player.value;
  const defs = client.model.definitions.value;
  const stats = onlineStats.value;
  const rooms = getLobbyRooms(defs);

  const [roomIdx, setRoomIdx] = useState(0);
  const safeIdx = rooms.length > 0 ? ((roomIdx % rooms.length) + rooms.length) % rooms.length : 0;
  const activeRoom = rooms[safeIdx] ?? null;

  const coins = client.model.getItemAmount("coin");
  const level = Number(client.model.getItemAmount("level") || 1n);
  const roomEntry = activeRoom?.entryAmount ?? 0n;
  const roomLocked = roomEntry > 0n && coins < roomEntry;
  const roomTitle = (activeRoom?.title || "NEWBIES").toUpperCase();
  const roomDesc = (activeRoom?.description || "BEST FOR BEGINNERS!").toUpperCase();
  const onlineCount = stats?.TotalOnline ?? 0;

  const openLeaderboard = () => {
    openDialog("leaderboard", (close) => <LeaderboardDialog client={client} onClose={close} />);
  };

  const openSettings = () => {
    openDialog("settings", (close) => (
      <SettingsDialog client={client} onClose={close} onLogout={logout} />
    ));
  };

  const [joining, setJoining] = useState(false);

  const handlePlayNow = async (room?: typeof activeRoom) => {
    if (joining) return;
    setJoining(true);
    try {
      const target = room ?? activeRoom ?? rooms[0] ?? null;
      const lobbyId = target?.lobbyId && target.lobbyId > 0 ? target.lobbyId : 1;
      const bet =
        (target?.minBet && target.minBet > 0n ? target.minBet : 0n) ||
        (target?.entryAmount && target.entryAmount > 0n ? target.entryAmount : 0n) ||
        500n;
      const joinable = 4096n; // Gin.Joinable
      const res = await playNow(client, {
        bet,
        queries: [{ $type: "FlagQuery", Flags: joinable | BigInt(lobbyId & 0xff), Mask: joinable | 0xffn }],
      });
      if (isActionOk(res) && client.model.table.value) {
        currentScreen.value = "table";
      } else {
        console.warn("[lobby] playNow failed:", res?.Error);
      }
    } finally {
      setJoining(false);
    }
  };

  const openSampleOffer = async () => {
    try {
      interface SampleOfferMod {
        open(c: typeof client, el: HTMLElement, onClose: () => void): void;
        close(el: HTMLElement): void;
      }
      const mod = await loadModule<SampleOfferMod>({
        id: "sample_offer",
        pakUrl: "./modules/sample_offer/dist/sample_offer.pak",
        webUrl: "/ginrummy/modules/sample_offer/dist/index.js",
      });
      const host = document.createElement("div");
      host.style.position = "absolute";
      host.style.left = "0";
      host.style.top = "0";
      host.style.width = "100%";
      host.style.height = "100%";
      host.style.zIndex = "1200";
      document.body.appendChild(host);
      mod.open(client, host, () => {
        mod.close(host);
        host.remove();
        unloadModule("sample_offer");
      });
    } catch (err) {
      console.error("[sample_offer] load failed:", err);
    }
  };

  return (
    <div class="screen col gin-lobby">
      <img class="bg-cover bg-glow" src={bgGlow} />

      {/* UST BAR */}
      <div class="row top-bar">
        <div class="row watch-pill">
          <img class="watch-icon" src={watchCollectIcon} />
          <div class="col watch-text">
            <div class="watch-title">WATCH &amp; COLLECT</div>
            <div class="watch-ready">READY</div>
          </div>
          <Badge count={1} />
        </div>

        <CurrencyPill client={client} itemId="coin" iconSrc={icoCoin} />

        <button class="get-coins-btn">
          <img class="bg-cover" src={btnGetCoins} />
          <div class="get-coins-lbl">GET COINS</div>
        </button>

        <CurrencyPill
          client={client}
          itemId="gem"
          iconSrc={icoGem}
          addIconSrc={icoAddGem}
        />

        <button class="circle-btn" onClick={openSettings}>
          <img class="circle-icon" src={icoSettings} />
        </button>
      </div>

      {/* ORTA 5 SUTUN */}
      <div class="row lobby-body">
        {/* 1) Sol: Profil + Leaderboard + Missions */}
        <div class="col profile-col">
          <div class="col center profile-box">
            <div class="row center avatar-ring">
              <div class="avatar-lvl">{level}</div>
            </div>
            <div class="row center xp-pill">
              <div class="xp-track">
                <div class="xp-fill" />
              </div>
              <div class="xp-lvl">{level}</div>
            </div>
            <div class="profile-nick">{player?.Nick || "Guest"}</div>
          </div>

          <button class="row center btn-pink" onClick={openLeaderboard}>
            <img class="mini-icon" src={miniTrophy} />
            <div>LEADERBOARD</div>
          </button>

          <button class="btn-red" onClick={() => void openSampleOffer()}>
            <div>MISSIONS</div>
            <Badge count={2} />
          </button>
        </div>

        {/* 2) CLASSIC GAME / PLAY NOW */}
        <div class="col panel-col col-classic">
          <img class="bg-cover bg-felt" src={cardBgGreen} />
          <div class="col-title">CLASSIC GAME</div>
          <img class="classic-logo" src={cardClassicLogo} />
          <div class="col center col-foot">
            <button
              class="btn-play-now shine-host"
              disabled={joining}
              onClick={() => void handlePlayNow()}
            >
              <div class="shine-bar" />
              {joining ? "..." : "PLAY NOW"}
            </button>
            <div class="online-lbl">{onlineCount} PLAYERS</div>
          </div>
        </div>

        {/* 3) LOBBIES (Canli Definitions odalari) */}
        <div class="col panel-col col-lobbies">
          <img class="bg-cover bg-felt" src={cardBgGreen} />
          <div class="col center lobby-dots">
            {rooms.map((r, i) => (
              <div
                key={r.id}
                class={i === safeIdx ? "lobby-dot active" : "lobby-dot"}
                onClick={() => setRoomIdx(i)}
              />
            ))}
          </div>

          <div class="col center lobby-head">
            <div class="room-desc">{roomDesc}</div>
            <div class="room-title">{roomTitle}</div>
          </div>

          <div class="row center mult-row">
            <div class="row center mult-item">
              <img class="mini-icon" src={miniLevelStar} />
              <div class="gold-txt">1X</div>
            </div>
            <div class="row center mult-item">
              <img class="mini-icon" src={miniTrophy} />
              <div class="gold-txt">1X</div>
            </div>
          </div>

          <div class="col center col-foot">
            <button
              class="col center btn-room-play"
              disabled={roomLocked || joining}
              onClick={() => void handlePlayNow(activeRoom)}
            >
              <div class="room-play-lbl">PLAY</div>
              <div class="row center room-cost">
                <img class="tiny-icon" src={icoCoin} />
                <div class="gold-sm">{formatCommas(roomEntry)}</div>
              </div>
            </button>

            <div class="row center pager-row">
              <button class="sm ghost" onClick={() => setRoomIdx((i) => i - 1)}>&lt;</button>
              <div class="swipe-hint">
                {rooms.length > 0 ? `${safeIdx + 1} / ${rooms.length}` : "-"}
              </div>
              <button class="sm ghost" onClick={() => setRoomIdx((i) => i + 1)}>&gt;</button>
            </div>
          </div>
        </div>

        {/* 4) PRIVATE */}
        <div class="col panel-col col-private">
          <img class="bg-cover bg-felt" src={tableBgPrivate} />
          <div class="col-title private-title">Private</div>
          <div class="col center col-foot">
            <button class="btn-blue">JOIN</button>
            <button class="btn-blue-deep">NEW TABLE</button>
          </div>
        </div>

        {/* 5) FREE COINS / INVITE */}
        <div class="col panel-col col-invite">
          <div class="col-title invite-title">FREE COINS</div>
          <img class="invite-girl" src={inviteGirl} />
          <button class="btn-purple shine-host">
            <div class="shine-bar" />
            INVITE
          </button>
          <img class="invite-coins" src={inviteCoins} />
        </div>
      </div>

      {/* ALT BAR */}
      <div class="row bottom-bar">
        <div class="row nav-group">
          <div class="col center nav-btn">
            <img class="nav-icon" src={icoFriends} />
            <div class="nav-lbl">FRIENDS</div>
          </div>
          <div class="col center nav-btn">
            <img class="nav-icon" src={icoHowToPlay} />
            <div class="nav-lbl">HOW TO PLAY</div>
          </div>
          <div class="col center nav-btn">
            <img class="nav-icon" src={icoInbox} />
            <div class="nav-lbl">INBOX</div>
            <Badge count={1} />
          </div>
        </div>

        <div class="row nav-group">
          <div class="col center nav-btn">
            <img class="nav-icon" src={icoDaily} />
            <div class="nav-lbl">DAILY BONUS</div>
            <Badge count={1} />
          </div>
          <div class="col center nav-btn">
            <img class="nav-icon" src={icoVideo} />
            <div class="nav-lbl">FREE COINS</div>
            <Badge count={1} />
          </div>
        </div>
      </div>
    </div>
  );
}
