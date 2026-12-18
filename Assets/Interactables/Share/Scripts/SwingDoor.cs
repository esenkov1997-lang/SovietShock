using Enemies;
using UnityEngine;
using UnityEngine.AI;

namespace Interactables
{
	// Маятниковая створка (открывается в обе стороны толчком, сама возвращается пружиной петли).
	// Вешается на саму створку: pivot объекта = ось петли (на оси стены, у края проёма). Направление полотна от
	// петли (локальная X или Z, в + или −), его ширина и толщина берутся из BoxCollider: длинная горизонтальная
	// сторона — ширина. Двустворчатая дверь = две независимые створки, у каждой свой SwingDoor.
	//
	// Почему не физика (HingeJoint): CharacterController не толкает Rigidbody и сам не толкается ими, поэтому
	// физическая дверь дрожит и застревает на игроке. Здесь створка — кинематическая: каждый кадр она находит
	// рядом "толкателей" (игрок — CharacterController, враги — NavMeshAgent) и не даёт полотну войти в них —
	// если кто-то идёт в створку, она отъезжает от него и сохраняет скорость толчка, а после пружина
	// возвращает её к закрытому положению (с перехлёстом через ноль, как у настоящей маятниковой двери).
	// Толкатель никогда не входит в полотно, а у максимального угла (откос) створку держит её коллайдер.
	//
	// Работает до контроллера игрока (DefaultExecutionOrder), чтобы створка успела отъехать до его Move в
	// этом же кадре; Look Ahead добавляет запас на скорость толкателя.
	[DefaultExecutionOrder(-50)]
	[RequireComponent(typeof(BoxCollider))]
	public class SwingDoor : MonoBehaviour
	{
		[Header("Створка")]
		[Tooltip("Максимальный угол открытия в каждую сторону, градусы. При петле на оси стены это 90 — дальше створку " +
			"не пускает откос проёма")]
		[SerializeField] private float maxAngle = 90f;
		[Tooltip("Отскок от максимального угла: 0 — останавливается, 1 — отлетает без потери скорости")]
		[Range(0f, 1f)]
		[SerializeField] private float limitBounce = 0.2f;

		[Header("Пружина петли")]
		[Tooltip("Насколько быстро пружина возвращает створку, колебаний в секунду. Больше — резче захлопывается")]
		[SerializeField] private float springFrequency = 0.6f;
		[Tooltip("Затухание качания: 1 — закрывается плавно, не проходя через ноль; 0.3 — пару раз качнётся туда-обратно; " +
			"0 — качается бесконечно")]
		[Range(0f, 1f)]
		[SerializeField] private float dampingRatio = 0.35f;
		[Tooltip("Предел скорости створки, градусы в секунду — чтобы рывок толкателя (телепорт, синхронная анимация) " +
			"не раскрутил её")]
		[SerializeField] private float maxAngularSpeed = 400f;

		[Header("Толкатели")]
		[Tooltip("Слои, на которых искать толкателей (игрок, враги). Толкателем считается объект с CharacterController " +
			"или включённым NavMeshAgent; остальное на этих слоях игнорируется")]
		[SerializeField] private LayerMask pusherLayers = ~0;
		[Tooltip("Зазор между толкателем и полотном, м. Створка начинает отъезжать, когда толкатель ближе этого " +
			"(поверх его радиуса и половины толщины полотна)")]
		[SerializeField] private float clearance = 0.05f;
		[Tooltip("На сколько секунд вперёд учитывать движение толкателя. Створка уезжает с запасом и бегущий игрок не " +
			"упирается в неё. Обычно 0.05–0.15")]
		[SerializeField] private float lookAhead = 0.1f;

		[Header("Звук")]
		[Tooltip("Источник звука на створке. Пустое — без звука")]
		[SerializeField] private AudioSource audioSource;
		[Tooltip("Звук толчка: когда створку сдвинули из покоя")]
		[SerializeField] private AudioClip pushClip;
		[Tooltip("Звук удара о максимальный угол")]
		[SerializeField] private AudioClip limitHitClip;
		[Tooltip("Скорость створки (градусы в секунду), при которой звук звучит на полную громкость. Медленнее — тише")]
		[SerializeField] private float fullVolumeSpeed = 200f;
		[Tooltip("Случайный разброс высоты звука, ±")]
		[Range(0f, 0.3f)]
		[SerializeField] private float pitchVariation = 0.08f;
		[Tooltip("На сколько метров враги слышат толчок створки (NoiseSystem). 0 — не шумит")]
		[SerializeField] private float pushNoiseRadius = 6f;

		[Header("Отладка")]
		[Tooltip("Рисовать в Scene view найденных толкателей и полотно")]
		[SerializeField] private bool debugDraw;

		// угол створки от закрытого положения, градусы; знак — в какую сторону открыта
		public float Angle => _angle;

		private const float RestAngle = 0.05f;
		private const float RestSpeed = 0.5f;
		private const int MaxColliders = 16;
		private const int MaxPushers = 8;

		private readonly Collider[] _overlap = new Collider[MaxColliders];
		private readonly Pusher[] _pushers = new Pusher[MaxPushers];
		// чей это толкатель (CharacterController или NavMeshAgent) — чтобы не считать одного врага по коллайдеру на каждую кость
		private readonly Component[] _owners = new Component[MaxPushers];
		private int _pusherCount;

		private BoxCollider _collider;
		private Quaternion _closedLocalRotation;
		// полотно в локальных осях створки: направление от петли к свободной кромке, длина от оси петли до кромки,
		// половина толщины, высота низа и верха — берутся из BoxCollider, вручную не задаются
		private Vector3 _leafDirection;
		private float _width;
		private float _halfThickness;
		private float _bottom;
		private float _top;

		private float _angle;
		private float _angularVelocity;
		private bool _atRest = true;

		private struct Pusher
		{
			public Vector3 Position;
			public Vector3 Velocity;
			public float Radius;
			public float Bottom;
			public float Top;
		}

		private void Awake()
		{
			_collider = GetComponent<BoxCollider>();
			_closedLocalRotation = transform.localRotation;

			MeasureLeaf(_collider, out _leafDirection, out _width, out _halfThickness);
			Vector3 center = _collider.center;
			Vector3 size = _collider.size;
			_bottom = center.y - size.y * 0.5f;
			_top = center.y + size.y * 0.5f;
		}

		// полотно идёт вдоль той горизонтальной оси коллайдера (X или Z), по которой он длиннее, в сторону его центра
		private static void MeasureLeaf(BoxCollider box, out Vector3 direction, out float width, out float halfThickness)
		{
			Vector3 center = box.center;
			Vector3 size = box.size;
			if (size.z >= size.x)
			{
				direction = new Vector3(0f, 0f, center.z >= 0f ? 1f : -1f);
				width = Mathf.Abs(center.z) + size.z * 0.5f;
				halfThickness = size.x * 0.5f;
			}
			else
			{
				direction = new Vector3(center.x >= 0f ? 1f : -1f, 0f, 0f);
				width = Mathf.Abs(center.x) + size.x * 0.5f;
				halfThickness = size.z * 0.5f;
			}
		}

		private void Update()
		{
			float dt = Time.deltaTime;
			if (dt <= 0f) return;

			FindPushers();
			if (_atRest && _pusherCount == 0) return;

			float previous = _angle;

			// пружина петли: тянет к нулю с затуханием (вторая производная угла)
			float omega = springFrequency * 2f * Mathf.PI;
			_angularVelocity += (-omega * omega * _angle - 2f * dampingRatio * omega * _angularVelocity) * dt;
			_angularVelocity = Mathf.Clamp(_angularVelocity, -maxAngularSpeed, maxAngularSpeed);
			_angle += _angularVelocity * dt;

			bool pushed = ApplyPushers(previous, dt);
			ApplyLimit();

			if (pushed && _atRest) PlaySound(pushClip, true);

			_atRest = _pusherCount == 0 && Mathf.Abs(_angle) < RestAngle && Mathf.Abs(_angularVelocity) < RestSpeed;
			if (_atRest)
			{
				_angle = 0f;
				_angularVelocity = 0f;
			}

			transform.localRotation = _closedLocalRotation * Quaternion.Euler(0f, _angle, 0f);
		}

		// собирает толкателей в радиусе досягаемости полотна (без повторов: у врага может быть много коллайдеров рэгдолла)
		private void FindPushers()
		{
			_pusherCount = 0;

			Vector3 hinge = transform.position;
			float reach = _width + _halfThickness + clearance + 1f;
			int count = Physics.OverlapSphereNonAlloc(hinge, reach, _overlap, pusherLayers, QueryTriggerInteraction.Ignore);

			for (int i = 0; i < count && _pusherCount < MaxPushers; i++)
			{
				Collider col = _overlap[i];
				Component owner;
				Pusher pusher;

				if (col is CharacterController controller)
				{
					owner = controller;
					Transform t = controller.transform;
					Vector3 scale = t.lossyScale;
					float halfHeight = controller.height * scale.y * 0.5f;
					Vector3 center = t.TransformPoint(controller.center);
					pusher.Position = center;
					pusher.Velocity = controller.velocity;
					pusher.Radius = controller.radius * Mathf.Max(scale.x, scale.z);
					pusher.Bottom = center.y - halfHeight;
					pusher.Top = center.y + halfHeight;
				}
				else
				{
					NavMeshAgent agent = col.GetComponentInParent<NavMeshAgent>();
					if (agent == null || !agent.enabled) continue;
					owner = agent;
					Vector3 position = agent.transform.position;
					pusher.Position = position;
					pusher.Velocity = agent.velocity;
					pusher.Radius = agent.radius;
					pusher.Bottom = position.y;
					pusher.Top = position.y + agent.height;
				}

				if (IsDuplicate(owner)) continue;
				_owners[_pusherCount] = owner;
				_pushers[_pusherCount++] = pusher;
			}
		}

		private bool IsDuplicate(Component owner)
		{
			for (int i = 0; i < _pusherCount; i++)
				if (_owners[i] == owner) return true;
			return false;
		}

		// не даёт полотну войти ни в одного толкателя. Возвращает true, если створку сдвинули
		private bool ApplyPushers(float previous, float dt)
		{
			if (_pusherCount == 0) return false;

			Transform parent = transform.parent;
			Quaternion closedWorld = parent != null ? parent.rotation * _closedLocalRotation : _closedLocalRotation;
			Quaternion toClosed = Quaternion.Inverse(closedWorld);
			Vector3 hinge = transform.position;
			float hingeBottom = hinge.y + _bottom;
			float hingeTop = hinge.y + _top;

			float lower = -maxAngle;
			float upper = maxAngle;

			for (int i = 0; i < _pusherCount; i++)
			{
				Pusher p = _pushers[i];
				if (p.Top < hingeBottom || p.Bottom > hingeTop) continue;

				float radius = p.Radius + _halfThickness + clearance;
				Vector3 velocity = new Vector3(p.Velocity.x, 0f, p.Velocity.z);

				// сторона определяется по текущему положению: толкатель с той стороны, где он сейчас, и толкает
				if (!AngleTo(toClosed * (p.Position - hinge), radius, out float psi, out float halfWidth)) continue;
				bool pushesUp = previous > psi;
				Constrain(psi, halfWidth, pushesUp, ref lower, ref upper);

				if (lookAhead > 0f && AngleTo(toClosed * (p.Position + velocity * lookAhead - hinge), radius, out float psiAhead, out float halfAhead))
					Constrain(psiAhead, halfAhead, pushesUp, ref lower, ref upper);

				if (debugDraw) Debug.DrawLine(hinge, p.Position, Color.yellow);
			}

			if (lower > upper)
			{
				// зажата с двух сторон — стоит, где стояла
				_angle = previous;
				_angularVelocity = 0f;
				return false;
			}

			float clamped = Mathf.Clamp(_angle, lower, upper);
			if (Mathf.Approximately(clamped, _angle)) return false;

			_angle = clamped;
			// створка получает скорость толчка — после ухода толкателя она по инерции качнётся дальше
			_angularVelocity = Mathf.Clamp((_angle - previous) / dt, -maxAngularSpeed, maxAngularSpeed);
			return true;
		}

		// угол (градусы, в той же системе, что и _angle), под которым толкатель виден от петли, и угловая полуширина,
		// которую он перекрывает для полотна длиной _width. false — толкатель вне досягаемости полотна
		private bool AngleTo(Vector3 local, float radius, out float psi, out float halfWidth)
		{
			psi = 0f;
			halfWidth = 0f;

			float r = Mathf.Sqrt(local.x * local.x + local.z * local.z);
			if (r < 0.001f || r > _width + radius) return false;

			// угол поворота вокруг Y, на который надо повернуть закрытое полотно, чтобы оно смотрело на толкателя —
			// тот же знак, что у Quaternion.Euler(0, θ, 0) в Update
			psi = Vector3.SignedAngle(_leafDirection, new Vector3(local.x, 0f, local.z), Vector3.up);

			if (r <= radius) halfWidth = 90f;
			else if (r <= _width) halfWidth = Mathf.Asin(radius / r) * Mathf.Rad2Deg;
			else
			{
				// толкатель дальше кромки: задевает только её угол
				float cos = (_width * _width + r * r - radius * radius) / (2f * _width * r);
				halfWidth = Mathf.Acos(Mathf.Clamp(cos, -1f, 1f)) * Mathf.Rad2Deg;
			}
			return true;
		}

		private static void Constrain(float psi, float halfWidth, bool pushesUp, ref float lower, ref float upper)
		{
			if (pushesUp) lower = Mathf.Max(lower, psi + halfWidth);
			else upper = Mathf.Min(upper, psi - halfWidth);
		}

		private void ApplyLimit()
		{
			if (Mathf.Abs(_angle) <= maxAngle) return;

			float hitSpeed = Mathf.Abs(_angularVelocity);
			_angle = Mathf.Sign(_angle) * maxAngle;
			if (Mathf.Sign(_angularVelocity) == Mathf.Sign(_angle))
			{
				_angularVelocity = -_angularVelocity * limitBounce;
				PlaySound(limitHitClip, false, hitSpeed);
			}
		}

		private void PlaySound(AudioClip clip, bool emitNoise, float speed = -1f)
		{
			if (speed < 0f) speed = Mathf.Abs(_angularVelocity);
			float volume = fullVolumeSpeed > 0f ? Mathf.Clamp01(speed / fullVolumeSpeed) : 1f;

			if (audioSource != null && clip != null && volume > 0.05f)
			{
				audioSource.pitch = 1f + Random.Range(-pitchVariation, pitchVariation);
				audioSource.PlayOneShot(clip, volume);
			}

			if (emitNoise) NoiseSystem.Emit(transform.position, pushNoiseRadius * volume, gameObject);
		}

		private void OnDrawGizmosSelected()
		{
			BoxCollider box = _collider != null ? _collider : GetComponent<BoxCollider>();
			if (box == null) return;

			MeasureLeaf(box, out Vector3 leaf, out float width, out _);
			leaf *= width;
			Transform parent = transform.parent;
			Quaternion closed = Application.isPlaying
				? (parent != null ? parent.rotation * _closedLocalRotation : _closedLocalRotation)
				: transform.rotation;
			Vector3 hinge = transform.position;

			// дуги хода свободной кромки до maxAngle в обе стороны
			Gizmos.color = new Color(1f, 0.6f, 0f, 0.8f);
			const int segments = 16;
			Vector3 prev = hinge + closed * Quaternion.Euler(0f, -maxAngle, 0f) * leaf;
			for (int i = 1; i <= segments; i++)
			{
				float a = Mathf.Lerp(-maxAngle, maxAngle, i / (float)segments);
				Vector3 next = hinge + closed * Quaternion.Euler(0f, a, 0f) * leaf;
				Gizmos.DrawLine(prev, next);
				prev = next;
			}
			Gizmos.DrawLine(hinge, hinge + Vector3.up * (box.center.y + box.size.y * 0.5f));
		}
	}
}
