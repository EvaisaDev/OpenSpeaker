namespace OpenSpeaker.Infrastructure.Input
{
	internal sealed class KeyChord(int[][] groups)
	{
		public static readonly KeyChord Empty = new([]);

		private readonly int[][] _groups = groups;

		public bool IsEmpty => _groups.Length == 0;

		public IReadOnlyList<int[]> Groups => _groups;

		public bool IsSatisfiedBy(HashSet<int> down)
		{
			if (_groups.Length == 0)
			{
				return false;
			}

			foreach (int[] group in _groups)
			{
				bool hit = false;
				foreach (int vk in group)
				{
					if (!down.Contains(vk))
					{
						continue;
					}

					hit = true;
					break;
				}
				if (!hit)
				{
					return false;
				}
			}
			return true;
		}
	}
}
