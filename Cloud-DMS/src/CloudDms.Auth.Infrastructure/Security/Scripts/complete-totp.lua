-- totp:attempts:{userId} key; limit=5 failures; lockout=900s
-- Success never deletes the key (contrast with complete-login.lua line 29).
-- Reading while locked does not refresh TTL (invariant: reading must not extend lockout).
local t=redis.call('TIME')
local now=tonumber(t[1])*1000+math.floor(tonumber(t[2])/1000)
local limit=5
local window=900000
local raw=redis.call('GET',KEYS[1])
local state={count=0,lockedUntil=0}
if raw then
  if #raw>256 then return '{}' end
  local ok,value=pcall(cjson.decode,raw)
  if not ok or type(value)~='table' or type(value.count)~='number' or value.count<0 or value.count%1~=0
    or type(value.lockedUntil)~='number' or value.lockedUntil<0 or value.lockedUntil%1~=0 then return '{}' end
  state=value
end
local function result(allowed,count,untilTime)
  return cjson.encode({allowed=allowed,count=count,lockedUntil=untilTime>0 and untilTime or cjson.null})
end
-- While locked: return locked state without touching TTL (do not extend).
if state.lockedUntil>now then return result(false,state.count,state.lockedUntil) end
-- Lockout window expired: reset.
if state.lockedUntil>0 then state={count=0,lockedUntil=0} end
if ARGV[1]=='get' then return result(true,state.count,0) end
-- valid=true: record success without deleting key (key kept so lockout count survives pending-token reissue).
if ARGV[1]=='true' then
  redis.call('SET',KEYS[1],cjson.encode(state),'KEEPTTL')
  return result(true,state.count,0)
end
if ARGV[1]~='false' then return '{}' end
state.count=state.count+1
if state.count>=limit then
  state.lockedUntil=now+window
  -- Only set TTL if not already locked (invariant: do not extend an existing lockout).
  redis.call('SET',KEYS[1],cjson.encode(state),'PX',window)
  return result(false,state.count,state.lockedUntil)
end
redis.call('SET',KEYS[1],cjson.encode(state),'PX',window)
return result(true,state.count,0)
