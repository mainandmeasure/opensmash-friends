-- SPDX-License-Identifier: GPL-3.0-or-later
-- The friends in Smash's own menus (menu.c runs this before each of the game's menu scripts).
-- The friends' drop-down is the companion's (companion\DropMenu.cs, drop.c, hud.c). What only the game can do for it is done here:
-- its own sounds and its own keyboard. And the way into an arena is walked here, button by button.
if osf or not UiScriptPlayer then return end
osf = {}
local ask = UiScriptPlayer.require2
function osf.do_(what, a, b) return ask("osf", what, a or "", b or "") end
function osf.log(t) ask("osf", "log", tostring(t)) end
function osf.get(k) return ask("osf", "get", k) end
function osf.set(k, v) ask("osf", "set", k, tostring(v)) end
function osf.label(t) return ask("osf", "label", t) end
function osf.event(...) ask("osf", "event", table.concat({...}, "\31")) end

-- the ways to somewhere else than an arena, by the game's own names
local AWAY = {training = "SEQUENCE_OTHER_TRAINING", bracket = "SEQUENCE_MELEE_TOURNAMENT"}

local dev = osf.get("dev") ~= ""   -- (a build for tests only)
function osf.tick()
  local sound = osf.do_("sound")
  if sound ~= "" and UiSoundManager then UiSoundManager:play_se_label(sound) end
  local wants = osf.do_("wants")
  local title, before = wants:match("^([^\31]+)\31(.*)$")
  local way = wants:match("^walk:(%l+)$")
  if wants == "vault" or wants == "replays" then osf.set("vault", wants) end
  if way then   -- (into an arena from the game's menus: as when the game starts with it)
    osf.do_("walkon")
    osf.set("walk", way) osf.set("walked", "")
    if osf.online and not AWAY[way] then osf.set("arena", "1") end
  end
  if title then
    osf.event("typing")
    osf.event("typed", osf.do_("type", title, before))
  end
  if dev then
    local c = ask("osf", "cmd", "")
    if c ~= "" then
      local f, e = load(c, "cmd")
      local ok, x = pcall(f or function() error(e, 0) end)
      osf.log("cmd " .. tostring(ok) .. " " .. tostring(x))
    end
  end
end

-- ---- the main menu

osf.patch = {}
local require_ = UiScriptPlayer.require
local patched = {}
UiScriptPlayer.require = function(name)
  local m = require_(name)
  local p = osf.patch[name]
  if p and not patched[name] then
    patched[name] = true
    local ok, e = pcall(p, m)
    if not ok then osf.log(name .. ": " .. tostring(e)) end
  end
  return m
end

osf.patch["menu/main/main_menu_footer"] = function(m)
  local update = m.update
  m.update = function(self, layer, ...)
    osf.tick()
    if layer and layer == osf.first then
      osf.do_("top")
      if osf.chest and osf.do_("there") == "1" then
        local tile = osf.chest
        osf.chest = nil
        local ok, e = pcall(function() for _, n in ipairs{"icon_sdw", "icon_off", "icon_on"} do tile:get_pane(n):set_visible(false) end end)
        if not ok then osf.log("the tile's picture: " .. tostring(e)) end
      end
    end
    if osf.online and osf.get("arena") == "1" then osf.set("arena", "") osf.set("go", "SEQUENCE_ONLINE_MELEE_ROOM") end
    if osf.get("go") ~= "" and layer and layer == osf.first then   -- (through the game's own Online, as its tile does: that connects first)
      if osf.get("asked") == "1" then osf.set("asked", "") osf.set("go", "") osf.set("walk", "")   -- (back here: no connection, and the game has said so)
      else
        osf.set("asked", "1")
        local r = update(self, layer, ...)
        layer.layout_root:set_enable_input(false)
        state:push(STATE_ONLINE_IN)
        return r
      end
    end
    if osf.online and osf.get("go") ~= "" and state and STATE_TERM and Network:is_connected() then
      osf.set("asked", "")
      local to = _G[osf.get("go")]
      osf.set("go", "")
      if to then root_type = to state:set(STATE_TERM) end
    end
    -- (as "go" above, but it needs no connection. Not while the menu still comes in: its next state would be put over this one, and it is at its first page for a moment on the way to Online)
    if osf.online and AWAY[osf.get("walk")] and state and STATE_TERM and (state:get() == STATE_ONLINE or state:get() == STATE_TOP) and state:count() >= 30 then
      local to = _G[AWAY[osf.get("walk")]]
      osf.set("walk", "")
      if to then root_type = to state:set(STATE_TERM) else osf.log("the game has no such place") end
    end
    if layer and layer == osf.first and osf.get("vault") ~= "" then
      local replay = osf.get("vault") == "replays" and SEQUENCE_COLLECTION_REPLAY and STATE_TERM
      osf.set("vault", "")
      local r = update(self, layer, ...)
      layer.layout_root:set_enable_input(false)
      if replay then root_type = SEQUENCE_COLLECTION_REPLAY state:set(STATE_TERM)
      else state:push(STATE_COLLECTION_IN) end   -- without a named route, let the player choose in the Vault
      return r
    end
    return update(self, layer, ...)
  end
end

-- the Vault's tile is My Arena: it opens the friends' menu at that page, and the Vault is on it. Without the companion it is the
-- Vault as ever. The chest makes room for the picture that the companion draws there (companion\DropMenu.cs).
osf.patch["menu/main/main_menu_layer_top"] = function(m)
  osf.first = m
  local initialize = m.initialize
  m.initialize = function(self, ...)
    local r = initialize(self, ...)
    local tile = self.button_table[button.COLLECTION]
    tile.func_decide = function()
      if osf.do_("open", "3") == "1" then tile.state = nil else tile.state = STATE_COLLECTION_IN end
    end
    osf.chest = self.layout_view:get_parts("set_parts_btn_colle")
    return r
  end
end

-- ---- into the arena by itself: the host's is created, a friend's is joined
-- Which screen it is on comes from the game's own layouts (the one that takes the buttons), read again before every press. One
-- button at a time; whatever is not expected here ends it, and the screen is the player's.

local PANELS = {"online_room_subwindow", "online_room_detail", "online_room_search_list", "online_room_search", "online_room_make", "online_room_top"}
local w = {panel = "", since = 0, pressed = 0, count = 0}

local function finish(why) osf.set("walk", "") osf.log("the way into the arena: " .. why) end

function osf.walk()
  local way = osf.get("walk")
  if way ~= w.way then w = {panel = "", since = 0, pressed = 0, count = 0, way = way} end
  if way == "" or not LayoutRootList or not LayoutRootList.online_room_top then return end
  local now, ended, open, shown, answers = osf.do_("walk"):match("(%d+) (%d+) (%d+) (%d+) (%d+)")
  now, open, shown, answers = tonumber(now), tonumber(open), tonumber(shown), tonumber(answers)
  if ended ~= "0" then return finish("the player goes on") end
  local panel = ""
  for _, n in ipairs(PANELS) do
    local r = LayoutRootList[n]
    if r and r:is_enable_input() then panel = n:sub(13) break end
  end
  if panel ~= w.panel then w.panel, w.since, w.step, w.took = panel, now, 0, nil osf.log("arena screen: " .. panel) end
  if not w.began then   -- (once in a game: who comes back from an arena wants to choose)
    if osf.get("walked") ~= "" then return finish("it was walked already") end
    osf.set("walked", "1")
    w.began = now
  end
  if AWAY[way] then   -- (from the arenas' door back to the main menu, which takes it from there)
    if now - w.began > 30000 then return finish("it took too long") end
    osf.do_("walk", "-")
    if panel == "" or now - w.since < 500 or now - w.pressed < 1500 then return end
    if panel ~= "top" or w.count > 3 then return finish("another screen: " .. panel) end
    w.count, w.pressed = w.count + 1, now
    osf.do_("walk", "B")
    return
  end
  local waits = way == "join" and panel == "top" and open == 0
  if waits then   -- (the friend's arena is not there yet; the player may do something else)
    if now - w.began > 300000 then finish("no friend's arena in five minutes") end
    w.waited = true
    return
  end
  if w.waited then w.waited = nil w.began = now end
  if now - w.began > 90000 then return finish("it took too long") end
  if panel == "" then return end   -- (between two screens, or a message of the game's: the player answers it)
  osf.do_("walk", "-")   -- (the player's buttons wait, B ends it)
  if now - w.since < 500 or now - w.pressed < 500 then return end
  local function press(b)
    w.count, w.pressed, w.step = w.count + 1, now, w.step + 1
    if w.count > 30 then return finish("too many presses") end
    osf.do_("walk", b)
  end
  if way == "setup" then
    if panel == "top" then press("A") else finish("choose rules on " .. panel) end
  elseif panel == "detail" then press(w.step % 2 == 0 and "RIGHT" or "A")   -- (Cancel is chosen first)
  elseif way == "host" then
    if panel == "top" then press("A")
    elseif panel == "make" then press("PLUS")
    else finish("another screen: " .. panel) end
  elseif panel == "top" then press(w.step == 0 and "DOWN" or "A")
  elseif panel == "make" then press("B")   -- (the first press down was not taken)
  elseif panel == "search" then w.answers = answers press("A")
  elseif panel == "search_list" then
    if answers == w.answers then return end
    if not w.answers then w.answers = answers press("X") return end   -- (begun on this very screen: its list is from before)
    if shown == 1 and not w.took then if now - w.since > 1000 and now - w.pressed > 1000 then w.took = true press("A") end
    elseif shown == 1 then   -- (an arena that opened this moment is in the answer, but not on the screen yet: once more)
      if now - w.pressed > 2500 then w.took = nil w.answers = answers press("X") end
    elseif shown > 1 then finish("the player picks one of " .. shown)
    elseif now - w.pressed > 4000 then w.answers = answers press("X") end
  else finish("another screen: " .. panel) end
end

osf.patch["common/state_function"] = function(m)
  local update = m.update
  if not update then return end
  m.update = function(...)
    if not osf.online then osf.tick() end   -- (the main menu says it itself)
    if LayoutRootList and LayoutRootList.online_room_top then
      local ok, e = pcall(osf.walk)
      if not ok then finish(tostring(e)) end
    end
    return update(...)
  end
end

osf.patch["menu/main/main_menu_layer_online"] = function(m)
  local initialize = m.initialize
  m.initialize = function(self, ...)
    if dev then osf.log("in online") end
    local r = initialize(self, ...)
    osf.online = self
    return r
  end
end

-- Stage select & Select Music: tell the companion so it can draw the red "Arena TV" banner above Randomize Music
-- and the "TV" tile under "All" in Select Music, and track whether a stage was picked.
osf.patch["common/stage_select_actor3"] = function(m)
  if m.initialize then
    local init = m.initialize
    m.initialize = function(self, ...)
      pcall(osf.event, "stage", "select")
      return init(self, ...)
    end
  end
  if m.finalize then
    local fin = m.finalize
    m.finalize = function(self, ...)
      pcall(osf.event, "stage", "end")
      return fin(self, ...)
    end
  end
  for _, fn in ipairs{"decide_stage", "on_decide", "func_decide"} do
    if m[fn] then
      local orig = m[fn]
      m[fn] = function(self, ...)
        local r = orig(self, ...)
        pcall(function()
          local isRandom = self and (self.is_random == true or self.stage_id == 0 or self.select_stage_id == 0 or tostring(self.stage_name or ""):lower():find("random", 1, true) ~= nil)
          osf.event("stage", isRandom and "random" or "picked")
        end)
        return r
      end
    end
  end
  for _, fn in ipairs{"cancel_stage", "on_cancel", "func_cancel"} do
    if m[fn] then
      local orig = m[fn]
      m[fn] = function(self, ...)
        pcall(osf.event, "stage", "cancel")
        return orig(self, ...)
      end
    end
  end
  if m.update_stage_preview_bgm_select then
    local bgm = m.update_stage_preview_bgm_select
    m.update_stage_preview_bgm_select = function(self, ...)
      pcall(osf.event, "stage", "select")
      return bgm(self, ...)
    end
  end
end

osf.patch["common/stage_select_bgm3"] = function(m)
  if m.initialize then
    local init = m.initialize
    m.initialize = function(self, ...)
      pcall(osf.event, "stage", "bgm")
      return init(self, ...)
    end
  end
  if m.finalize then
    local fin = m.finalize
    m.finalize = function(self, ...)
      pcall(osf.event, "stage", "select")
      return fin(self, ...)
    end
  end
end
