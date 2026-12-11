-- KEYS[1] = "pending:{token}", ARGV[1] = action ("set"|"consume"), ARGV[2] = userId (set only), ARGV[3] = ttl seconds (set only)
local action = ARGV[1]
if action == 'set' then
  local ok = redis.call('SET', KEYS[1], ARGV[2], 'EX', tonumber(ARGV[3]), 'NX')
  if ok then return 'ok' end
  return 'conflict'
end
if action == 'consume' then
  local val = redis.call('GET', KEYS[1])
  if val then redis.call('DEL', KEYS[1]) end
  return val or ''
end
return ''
