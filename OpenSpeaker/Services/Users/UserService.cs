using System.Collections.Concurrent;
using OpenSpeaker.Data;
using OpenSpeaker.Models;
namespace OpenSpeaker.Services.Users
{
	internal sealed class UserService(UserRepository userRepo) : IUserService
	{
		private static readonly TimeSpan TouchThrottle = TimeSpan.FromSeconds(30);

		private readonly UserRepository _userRepo = userRepo;
		private readonly object _lock = new();
		private readonly ConcurrentDictionary<string, DateTime> _lastTouch = new();
		private DateTime _lastTouchPrune = DateTime.UtcNow;

		private Task LockedAsync(Action action)
		{
			return Task.Run(() => { lock (_lock) { action(); } });
		}

		private Task<T> LockedAsync<T>(Func<T> func)
		{
			return Task.Run(() => { lock (_lock) { return func(); } });
		}

		public Task<UserRecord> GetOrCreateAsync(string twitchId, string username)
		{
			return LockedAsync(() =>
			{
				UserRecord? user = _userRepo.FindByTwitchId(twitchId);
				if (user != null)
				{
					if (user.Username != username)
					{
						user.Username = username;
						_userRepo.Upsert(user);
					}
					return user;
				}

				user = new UserRecord { TwitchId = twitchId, Username = username };
				_userRepo.Upsert(user);
				return user;
			});
		}

		public Task UpdateSubscribedAsync(string twitchId, bool isSubscribed)
		{
			return LockedAsync(() =>
			{
				UserRecord? user = _userRepo.FindByTwitchId(twitchId);
				if (user == null || user.IsSubscribed == isSubscribed)
				{
					return;
				}

				user.IsSubscribed = isSubscribed;
				_userRepo.Upsert(user);
			});
		}

		public Task TouchLastActiveAsync(string twitchId, string username)
		{
			return !ShouldTouch(twitchId)
				? Task.CompletedTask
				: LockedAsync(() =>
			{
				UserRecord? user = _userRepo.FindByTwitchId(twitchId);
				if (user == null)
				{
					user = new UserRecord { TwitchId = twitchId, Username = username, LastActive = DateTime.Now };
					_userRepo.Upsert(user);
					return;
				}
				user.Username = username;
				user.LastActive = DateTime.Now;
				_userRepo.Upsert(user);
			});
		}

		public Task TouchLastActiveAsync(UserRecord user, string username)
		{
			return !ShouldTouch(user.TwitchId)
				? Task.CompletedTask
				: LockedAsync(() =>
			{
				user.Username = username;
				user.LastActive = DateTime.Now;
				_userRepo.Upsert(user);
			});
		}

		private bool ShouldTouch(string twitchId)
		{
			DateTime now = DateTime.UtcNow;
			if (_lastTouch.TryGetValue(twitchId, out DateTime last) && now - last < TouchThrottle)
			{
				return false;
			}

			_lastTouch[twitchId] = now;

			if (now - _lastTouchPrune > TouchThrottle)
			{
				_lastTouchPrune = now;
				foreach (KeyValuePair<string, DateTime> entry in _lastTouch)
				{
					if (now - entry.Value >= TouchThrottle)
					{
						_ = _lastTouch.TryRemove(entry.Key, out _);
					}
				}
			}
			return true;
		}

		public Task AddPastVoiceAsync(string twitchId, string voiceId, string engineId)
		{
			return string.IsNullOrEmpty(voiceId)
				? Task.CompletedTask
				: LockedAsync(() =>
			{
				UserRecord? user = _userRepo.FindByTwitchId(twitchId);
				if (user == null)
				{
					return;
				}

				PastVoiceEntry? existing = user.PastVoices.FirstOrDefault(v => v.VoiceId == voiceId && v.EngineId == engineId);
				if (existing != null)
				{
					existing.LastUsed = DateTime.UtcNow;
				}
				else
				{
					user.PastVoices.Add(new PastVoiceEntry { VoiceId = voiceId, EngineId = engineId, LastUsed = DateTime.UtcNow });
				}

				user.PastVoices = [.. user.PastVoices.OrderByDescending(v => v.LastUsed)];
				_userRepo.Upsert(user);
			});
		}

		public async Task SetIgnoredAsync(string username, bool ignored)
		{
			await UpdateByUsernameAsync(username, u => u.IsIgnored = ignored).ConfigureAwait(true);
		}

		public async Task SetForcedAsync(string username, bool forced)
		{
			await UpdateByUsernameAsync(username, u => u.IsForced = forced).ConfigureAwait(true);
		}

		public async Task SetRegularAsync(string username, bool regular)
		{
			await UpdateByUsernameAsync(username, u => u.IsRegular = regular).ConfigureAwait(true);
		}

		public async Task SetNicknameAsync(string username, string nickname)
		{
			await UpdateByUsernameAsync(username, u => u.Nickname = nickname).ConfigureAwait(true);
		}

		public Task SetStickyRandomVoiceAsync(string twitchId, string voiceId, string engineId)
		{
			return LockedAsync(() =>
			{
				UserRecord? user = _userRepo.FindByTwitchId(twitchId);
				if (user == null)
				{
					return;
				}

				user.StickyVoiceId = voiceId;
				user.StickyVoiceEngineId = engineId;
				_userRepo.Upsert(user);
			});
		}

		public async Task AssignLastVoiceAsync(string username, string voiceId, string engineId)
		{
			await UpdateByUsernameAsync(username, u =>
			{
				u.StickyVoiceId = voiceId;
				u.StickyVoiceEngineId = engineId;
			}).ConfigureAwait(true);
		}

		public async Task ResetRandomVoiceAsync(string username)
		{
			await UpdateByUsernameAsync(username, u =>
			{
				u.StickyVoiceId = string.Empty;
				u.StickyVoiceEngineId = string.Empty;
			}).ConfigureAwait(true);
		}

		private Task UpdateByUsernameAsync(string username, Action<UserRecord> update)
		{
			return LockedAsync(() =>
			{
				UserRecord? user = _userRepo.FindByUsername(username);
				if (user == null)
				{
					return;
				}

				update(user);
				_userRepo.Upsert(user);
			});
		}
	}
}
