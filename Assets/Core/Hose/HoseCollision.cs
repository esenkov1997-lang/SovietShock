using System.Collections.Generic;
using UnityEngine;

namespace Hoses
{
	// Столкновения точек шланга с коллайдерами сцены. Коллайдеры рядом ищутся один раз за кадр, контакты — каждый
	// подшаг: контакт — это плоскость, за которую точка не должна заходить. Шланг ничего не толкает сам, только
	// уступает: игрок и предметы его задевают, он их — нет.
	public class HoseCollision
	{
		private const int MaxContacts = 4;
		private const float MinSidewaysShare = 0.15f;
		// подвижное тело зашло в шланг глубже — значит, шлангу некуда отступать (натянут), и он проскальзывает сквозь тело
		private const float MaxDynamicDepth = 0.2f;
		// на сколько подвижное тело может сдвинуть точку за подшаг, м: глубже — вытолкнет за несколько, без рывка
		private const float MaxDynamicPush = 0.04f;
		// запас вокруг шланга, в котором движение чужих коллайдеров будит уснувший шланг
		private const float WakeMargin = 0.3f;
		private const float WakeDistance = 0.002f;
		private const float WakeAngle = 0.5f;

		private struct Nearby
		{
			public Collider Collider;
			public Bounds Bounds;
			public Vector3 Position;
			public Quaternion Rotation;
			public bool Dynamic;
			// для CharacterController — отрезок-ось капсулы и радиус
			public bool IsCharacter;
			public Vector3 Bottom;
			public Vector3 Top;
			public float Radius;
		}

		private struct Contact
		{
			public Vector3 Normal;
			public float Offset;
			public float Pushed;
			public bool Dynamic;
		}

		private static readonly Collider[] Buffer = new Collider[64];
		private static SphereCollider _probe;

		private readonly List<Nearby> _nearby = new List<Nearby>();
		private readonly List<Nearby> _watched = new List<Nearby>();
		private readonly Contact[] _contacts;
		private readonly int[] _contactCounts;

		private Bounds _watchedBounds;
		// точки приходят относительно неё (см. HoseSimulation), запросы к физике — в мировых координатах
		private Vector3 _origin;

		public HoseCollision(int pointCount)
		{
			_contacts = new Contact[pointCount * MaxContacts];
			_contactCounts = new int[pointCount];
		}

		public void FindColliders(Bounds bounds, in HoseSettings settings)
		{
			bounds.Expand(2f * (settings.Radius + 0.1f));
			Collect(bounds, settings, _nearby);
		}

		// ---------- Контакты ----------

		public void FindContacts(Vector3[] from, Vector3[] to, bool[] skip, Vector3 origin, in HoseSettings settings)
		{
			_origin = origin;
			float skin = settings.Radius * 0.25f + 0.001f;
			SphereCollider probe = GetProbe();
			probe.radius = settings.Radius + skin;

			for (int i = 0; i < to.Length; i++)
			{
				_contactCounts[i] = 0;
				if (skip[i] || _nearby.Count == 0) continue;

				PreventTunneling(i, from[i], ref to[i], settings);

				Bounds area = new Bounds(to[i] + origin, Vector3.one * (2f * probe.radius));
				for (int c = 0; c < _nearby.Count; c++)
				{
					Nearby near = _nearby[c];
					if (!near.Bounds.Intersects(area)) continue;
					if (!TryGetPenetration(near, probe, to[i] + origin, out Vector3 normal, out float depth)) continue;
					if (near.Dynamic)
					{
						if (depth > MaxDynamicDepth + probe.radius) continue;
						depth = Mathf.Min(depth, skin + MaxDynamicPush);
					}
					AddContact(i, normal, Vector3.Dot(normal, to[i]) + depth - skin, near.Dynamic);
				}
				ResolveSqueezed(i, to[i]);
			}
		}

		private static bool TryGetPenetration(in Nearby near, SphereCollider probe, Vector3 point, out Vector3 normal, out float depth)
		{
			if (!near.IsCharacter)
				return Physics.ComputePenetration(probe, point, Quaternion.identity,
					near.Collider, near.Position, near.Rotation, out normal, out depth);

			float height = Mathf.Clamp(point.y, near.Bottom.y, near.Top.y);
			Vector3 away = point - new Vector3(near.Bottom.x, height, near.Bottom.z);
			float distance = away.magnitude;
			normal = distance > 1e-5f ? away / distance : Vector3.right;
			depth = near.Radius + probe.radius - distance;
			return depth > 0f;
		}

		// за подшаг точка пролетела больше своего радиуса — могла проскочить тонкую стену, проверяем весь путь
		private void PreventTunneling(int index, Vector3 from, ref Vector3 to, in HoseSettings settings)
		{
			Vector3 path = to - from;
			float distance = path.magnitude;
			if (distance <= settings.Radius) return;
			if (!TrySweep(from, path / distance, distance, settings, out RaycastHit hit)) return;

			to = hit.point - _origin + hit.normal * settings.Radius;
			AddContact(index, hit.normal, Vector3.Dot(hit.normal, to), IsDynamic(hit.collider));
		}

		// Луч из центра точки, а не сфера: сфера не замечает поверхность, которой уже касается, и точка проходила бы сквозь неё
		private bool TrySweep(Vector3 from, Vector3 direction, float distance, in HoseSettings settings, out RaycastHit hit) =>
			Physics.Raycast(from + _origin, direction, out hit, distance + settings.Radius,
				settings.Layers, QueryTriggerInteraction.Ignore)
			&& !IsIgnored(hit.collider, settings.IgnoredColliders);

		// Начальная форма могла пройти сквозь пол или стену, и шланг остался бы за ними. Идём от креплений к середине:
		// точка, до которой от соседней не добраться напрямую, ставится перед препятствием, а длину потом восстановит физика
		public void KeepReachable(Vector3[] points, bool[] pinned, bool hasEnd, Vector3 origin, in HoseSettings settings)
		{
			_origin = origin;
			int middle = hasEnd ? points.Length / 2 : points.Length - 1;
			for (int i = 1; i <= middle; i++)
			{
				if (!pinned[i]) points[i] = Reach(points[i - 1], points[i], settings);
			}
			for (int i = points.Length - 2; i > middle; i--)
			{
				if (!pinned[i]) points[i] = Reach(points[i + 1], points[i], settings);
			}
		}

		private Vector3 Reach(Vector3 from, Vector3 to, in HoseSettings settings)
		{
			Vector3 path = to - from;
			float distance = path.magnitude;
			if (distance < 1e-6f || !TrySweep(from, path / distance, distance, settings, out RaycastHit hit)) return to;
			return hit.point - _origin + hit.normal * settings.Radius;
		}

		private void AddContact(int point, Vector3 normal, float offset, bool dynamic)
		{
			int count = _contactCounts[point];
			if (count == MaxContacts) return;
			_contacts[point * MaxContacts + count] = new Contact { Normal = normal, Offset = offset, Dynamic = dynamic };
			_contactCounts[point] = count + 1;
		}

		// Точку зажало между полом или стеной и чем-то подвижным: игрок наступает на шланг. Обеим поверхностям не
		// угодить, точка дрожала бы. Поэтому подвижное не давит шланг в пол, а сдвигает его вбок по полу
		private void ResolveSqueezed(int point, Vector3 position)
		{
			int first = point * MaxContacts;
			for (int d = first; d < first + _contactCounts[point]; d++)
			{
				if (!_contacts[d].Dynamic) continue;
				for (int s = first; s < first + _contactCounts[point]; s++)
				{
					if (_contacts[s].Dynamic) continue;
					float against = Vector3.Dot(_contacts[d].Normal, _contacts[s].Normal);
					if (against > -0.1f) continue;

					Vector3 sideways = _contacts[d].Normal - _contacts[s].Normal * against;
					float share = sideways.magnitude;
					// наступили ровно сверху, вбок толкать некуда — шланг остаётся под ногой
					bool canSlide = share > MinSidewaysShare;
					Vector3 normal = canSlide ? sideways / share : Vector3.zero;
					float depth = _contacts[d].Offset - Vector3.Dot(_contacts[d].Normal, position);
					_contacts[d].Normal = normal;
					_contacts[d].Offset = canSlide ? Vector3.Dot(normal, position) + Mathf.Min(depth / share, MaxDynamicPush) : 0f;
					if (!canSlide) break;
				}
			}
		}

		// onlyStatic — только пол и стены. Ими цикл и заканчивается: сквозь них шланг не проходит никогда, а перед игроком
		// и предметами уступает, если иначе пришлось бы растянуться
		public void SolveContacts(Vector3[] points, bool onlyStatic)
		{
			for (int p = 0; p < points.Length; p++)
			{
				int first = p * MaxContacts;
				for (int i = first; i < first + _contactCounts[p]; i++)
				{
					if (onlyStatic && _contacts[i].Dynamic) continue;
					float depth = _contacts[i].Offset - Vector3.Dot(_contacts[i].Normal, points[p]);
					if (depth <= 0f) continue;
					points[p] += _contacts[i].Normal * depth;
					_contacts[i].Pushed += depth;
				}
			}
		}

		// Трение: скольжение вдоль поверхности гасится пропорционально силе прижатия, слабое — полностью (шланг лежит,
		// а не ползёт). Заодно ограничивается скорость отскока от поверхности.
		// dynamic — трение о подвижные тела; оно применяется до решения длин, иначе игрок растягивал бы шланг трением
		public void ApplyFriction(Vector3[] points, Vector3[] previous, float friction, float maxPushOut,
			bool dynamic)
		{
			for (int p = 0; p < points.Length; p++)
			{
				int first = p * MaxContacts;
				for (int i = first; i < first + _contactCounts[p]; i++)
				{
					Contact contact = _contacts[i];
					if (contact.Dynamic != dynamic || contact.Pushed <= 0f) continue;

					Vector3 step = points[p] - previous[p];
					float away = Vector3.Dot(step, contact.Normal);
					Vector3 slide = step - contact.Normal * away;
					float slideDistance = slide.magnitude;
					if (slideDistance > 1e-8f)
						points[p] -= slide * Mathf.Min(1f, friction * contact.Pushed / slideDistance);

					if (away > maxPushOut) previous[p] += contact.Normal * (away - maxPushOut);
				}
			}
		}

		// ---------- Сон ----------

		// Запоминает, что стоит вокруг уснувшего шланга
		public void WatchSurroundings(Bounds bounds, in HoseSettings settings)
		{
			bounds.Expand(2f * (settings.Radius + WakeMargin));
			_watchedBounds = bounds;
			Collect(bounds, settings, _watched);
		}

		// Что-то рядом появилось, исчезло или сдвинулось — шланг пора будить
		public bool SurroundingsChanged(in HoseSettings settings)
		{
			Collect(_watchedBounds, settings, _nearby);
			if (_nearby.Count != _watched.Count) return true;
			for (int i = 0; i < _nearby.Count; i++)
			{
				if (!IsWatchedInPlace(_nearby[i])) return true;
			}
			return false;
		}

		private bool IsWatchedInPlace(in Nearby near)
		{
			for (int i = 0; i < _watched.Count; i++)
			{
				if (_watched[i].Collider != near.Collider) continue;
				return (_watched[i].Position - near.Position).sqrMagnitude < WakeDistance * WakeDistance
				       && Quaternion.Angle(_watched[i].Rotation, near.Rotation) < WakeAngle;
			}
			return false;
		}

		// ---------- Поиск коллайдеров ----------

		private static void Collect(Bounds bounds, in HoseSettings settings, List<Nearby> result)
		{
			result.Clear();
			int count = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents, Buffer, Quaternion.identity,
				settings.Layers, QueryTriggerInteraction.Ignore);
			for (int i = 0; i < count; i++)
			{
				Collider collider = Buffer[i];
				Buffer[i] = null;
				if (IsIgnored(collider, settings.IgnoredColliders)) continue;

				collider.transform.GetPositionAndRotation(out Vector3 position, out Quaternion rotation);
				Nearby near = new Nearby
				{
					Collider = collider,
					Bounds = collider.bounds,
					Position = position,
					Rotation = rotation,
					Dynamic = IsDynamic(collider)
				};
				if (collider is CharacterController character) SetCharacterCapsule(ref near, character);
				result.Add(near);
			}
		}

		// Внутри физики капсула CharacterController меньше заданной и висит над полом на skinWidth — лежащий шланг она бы
		// перешагивала. Поэтому берём её настоящие размеры и опускаем низ до пола
		private static void SetCharacterCapsule(ref Nearby near, CharacterController character)
		{
			Vector3 scale = character.transform.lossyScale;
			float radius = character.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
			float half = Mathf.Max(0f, character.height * Mathf.Abs(scale.y) * 0.5f - radius);
			Vector3 center = character.transform.TransformPoint(character.center);

			near.IsCharacter = true;
			near.Radius = radius;
			near.Top = center + Vector3.up * half;
			near.Bottom = center + Vector3.down * (half + character.skinWidth);
			near.Bounds = new Bounds(near.Top, Vector3.one * (2f * radius));
			near.Bounds.Encapsulate(new Bounds(near.Bottom, Vector3.one * (2f * radius)));
		}

		private static bool IsDynamic(Collider collider) =>
			collider.attachedRigidbody != null || collider.GetComponentInParent<CharacterController>() != null;

		private static bool IsIgnored(Collider collider, IReadOnlyList<Collider> ignored)
		{
			if (ignored == null) return false;
			for (int i = 0; i < ignored.Count; i++)
			{
				if (ignored[i] == collider) return true;
			}
			return false;
		}

		// ComputePenetration умеет считать пересечение с любым коллайдером (в том числе с невыпуклым MeshCollider), но
		// ему нужен настоящий включённый SphereCollider. Он один на все шланги и стоит далеко за пределами уровня
		private static SphereCollider GetProbe()
		{
			if (_probe != null) return _probe;
			GameObject probeObject = new GameObject("HoseCollisionProbe") { hideFlags = HideFlags.HideInHierarchy, layer = 2 };
			probeObject.transform.position = new Vector3(0f, -10000f, 0f);
			Object.DontDestroyOnLoad(probeObject);
			_probe = probeObject.AddComponent<SphereCollider>();
			_probe.isTrigger = true;
			return _probe;
		}
	}
}
