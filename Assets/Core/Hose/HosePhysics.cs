using System.Collections.Generic;
using UnityEngine;

namespace Hoses
{
	// Физика шланга, кабеля или провода между двумя креплениями. Здесь всё, что не зависит от способа показа:
	// настройки, крепления, порядок кадра, сон, гизмо. Сам расчёт — HoseSimulation. Показ — в наследнике: сейчас это
	// BoneHose (кости skinned mesh), позже можно добавить трубку, которую скрипт строит сам: для этого
	// достаточно реализовать методы из раздела "Вывод".
	//
	// LateUpdate с очень поздним порядком: после Animator, процедурной анимации оружия, контроллера игрока и
	// Cinemachine — крепления уже стоят там, где их увидит игрок, и шланг не отстаёт от них на кадр.
	[DefaultExecutionOrder(1000)]
	public abstract class HosePhysics : MonoBehaviour
	{
		// насколько должно сдвинуться крепление, чтобы это считалось движением
		private const float MoveDistance = 0.0001f;
		private const float MoveAngle = 0.05f;
		private const float SleepDelay = 0.5f;
		private const float WakeCheckInterval = 0.05f;
		private const float MaxResumeLengthError = 0.02f;

		[Header("Крепления")]
		[Tooltip("Начало шланга. Если объект не задан — начало остаётся на своём месте относительно объекта шланга")]
		[SerializeField] private HoseAnchor startAnchor = new HoseAnchor();
		[Tooltip("Конец шланга. Если объект не задан — конец свободно висит")]
		[SerializeField] private HoseAnchor endAnchor = new HoseAnchor();

		[Header("Физика")]
		[Tooltip("Вес: множитель гравитации проекта. 1 — обычный, 2 — тяжёлый, провисает сильнее, 0 — невесомость")]
		[SerializeField] private float gravity = 1f;
		[Tooltip("Как быстро гаснут колебания. 0 — почти не гаснут, 1–3 — обычный шланг, 10 — как в густой жидкости")]
		[SerializeField, Min(0f)] private float damping = 2f;
		[Tooltip("Жёсткость на изгиб. 0 — верёвка, 0.3 — мягкий кабель, 0.5 — резиновый шланг, 1 — почти прут. " +
			"Одинаково выглядит на шлангах любой длины")]
		[SerializeField, Range(0f, 1f)] private float bendStiffness = 0.4f;
		[Tooltip("К какой форме тянет жёсткость. 1 — к форме из модели: чем больше жёсткость, тем точнее шланг её держит. " +
			"0 — к прямой линии: жёсткий шланг выпрямляется")]
		[SerializeField, Range(0f, 1f)] private float shapeMemory = 1f;
		[Tooltip("Дополнительная жёсткость возле креплений: чем больше, тем плавнее шланг выходит из них. " +
			"Работает, только если больше обычной жёсткости")]
		[SerializeField, Range(0f, 1f)] private float anchorStiffness = 0.5f;
		[Tooltip("Скручивание вокруг своей оси. Включено — поворот креплений закручивает шланг по всей длине. " +
			"Выключено — шланг только гнётся, а его конец свободно проворачивается в креплении End Anchor")]
		[SerializeField] private bool twist = true;
		[Tooltip("Точность расчёта. Больше — точнее держится жёсткость, но дороже. Длина сохраняется при любом значении. " +
			"8 хватает для 10–15 костей, для 25 и больше ставь 12–16")]
		[SerializeField, Range(1, 32)] private int iterations = 8;
		[Tooltip("Насколько движение креплений раскачивает шланг. 0 — движется вместе с ними как жёсткий, 1 — полная инерция. " +
			"Для оружия обычно 0.2–0.5, для мира 1")]
		[SerializeField, Range(0f, 1f)] private float inertia = 1f;
		[Tooltip("Сдвиг крепления за один кадр, который считается телепортом (метры): шланг переносится без рывка")]
		[SerializeField, Min(0.01f)] private float teleportDistance = 1.5f;
		[Tooltip("До скольки секунд физики просчитать сразу при появлении, чтобы шланг появился уже провисшим, а не падал на глазах. " +
			"Расчёт прекращается раньше, если шланг успокоился")]
		[SerializeField, Range(0f, 5f)] private float settleTime = 3f;

		[Header("Столкновения")]
		[SerializeField] private bool collisions;
		[Tooltip("Радиус шланга для столкновений, метры")]
		[SerializeField, Min(0.001f)] private float collisionRadius = 0.02f;
		[Tooltip("С какими слоями сталкивается. Чтобы игрок задевал шланг, здесь должен быть слой его капсулы")]
		[SerializeField] private LayerMask collisionLayers = ~0;
		[Tooltip("Трение о поверхности. 0 — скользит как по льду")]
		[SerializeField, Range(0f, 1f)] private float friction = 0.5f;
		[Tooltip("Коллайдеры, которые шланг не замечает, — например, корпус, из которого он выходит")]
		[SerializeField] private Collider[] ignoredColliders = new Collider[0];

		[Header("Оптимизация")]
		[Tooltip("Не считать физику, когда шланг неподвижен, далеко или не виден")]
		[SerializeField] private bool optimize = true;
		[Tooltip("Дальше этого расстояния от камеры физика не считается, метры")]
		[SerializeField, Min(0f)] private float maxDistance = 25f;
		[Tooltip("Шланг засыпает, когда все его точки движутся медленнее, м/с")]
		[SerializeField, Min(0f)] private float sleepSpeed = 0.01f;

		[Header("Отладка")]
		[Tooltip("Показывать гизмо всегда, а не только когда шланг выделен")]
		[SerializeField] private bool alwaysDrawGizmos;

		private HoseSimulation _simulation;
		private HoseFrames _frames;
		private bool _needsReset;
		private bool _culled;
		private bool _asleep;
		private float _stillTime;
		private float _nextWakeCheck;

		public HoseSimulation Simulation => _simulation;
		public bool IsAsleep => _asleep;
		public bool IsCulled => _culled;

		// ---------- Вывод (реализует наследник) ----------

		// Исходная форма шланга: точки в мире от начала к концу. Вызывается и в редакторе — для гизмо.
		// false — шланг не настроен, причина в error
		protected abstract bool TryGetRestPoints(List<Vector3> points, out string error);
		// Один раз при старте. rotations — повороты точек исходной формы (Z вдоль шланга)
		protected abstract void InitializeOutput(Vector3[] points, Quaternion[] rotations);
		protected abstract void WriteOutput(Vector3[] points, Quaternion[] rotations);
		// Кто-то сдвинул показанный шланг после последнего WriteOutput (родитель, Animator) — спящему надо вернуть позу
		protected virtual bool IsOutputDisturbed() => false;
		protected abstract bool IsVisible { get; }
		// к чему крепится начало, если крепление не задано
		protected virtual Transform DefaultAnchor => transform;

		// ---------- Управление из других скриптов ----------

		// target = null — отцепить конец, он повиснет свободно
		public void SetEndAnchor(Transform target)
		{
			if (endAnchor.Target == target) return;
			endAnchor.Target = target;
			if (target != null) _needsReset = true;
			WakeUp();
		}

		public void WakeUp()
		{
			_asleep = false;
			_stillTime = 0f;
		}

		// Поставить шланг между креплениями заново
		public void ResetHose() => _needsReset = true;

		// ---------- Кадр ----------

		private void Awake()
		{
			List<Vector3> rest = new List<Vector3>();
			if (!TryGetRestPoints(rest, out string error))
			{
				Debug.LogError($"{name}: шланг не настроен — {error}", this);
				enabled = false;
				return;
			}

			Vector3[] points = rest.ToArray();
			GetRestPoses(points, out Quaternion[] rotations, out HosePose restStart, out HosePose restEnd);
			_simulation = new HoseSimulation(points, restStart, restEnd);
			_frames = new HoseFrames(points.Length);
			startAnchor.CaptureRest(StartTarget, restStart);
			if (endAnchor.Target != null) endAnchor.CaptureRest(endAnchor.Target, restEnd);
			InitializeOutput(points, rotations);
		}

		// Сброс откладывается до LateUpdate: сразу после включения Animator ещё не поставил крепления на место
		private void OnEnable()
		{
			_needsReset = true;
			WakeUp();
			// шланги, включённые в одном кадре, проверяют окружение в разное время
			_nextWakeCheck = Time.time + Random.value * WakeCheckInterval;
		}

		private void OnValidate() => WakeUp();

		private void LateUpdate() => Tick(Time.deltaTime);

		private void Tick(float deltaTime)
		{
			bool hasEnd = endAnchor.Target != null;
			HosePose start = GetStartPose();
			HosePose end = hasEnd ? endAnchor.GetPose(endAnchor.Target, endAnchor.Exit == HoseExit.RestPose, true) : start;
			HoseSettings settings = GetSettings();

			if (_needsReset)
			{
				ResetSimulation(start, end, hasEnd, settings);
				return;
			}

			bool changed = hasEnd != _simulation.HasEnd;
			bool moved = changed || HasMoved(_simulation.Start, start) || (hasEnd && HasMoved(_simulation.End, end));

			// пауза: время стоит, но если крепления передвинули — шланг остаётся на них
			if (deltaTime <= 0f)
			{
				if (!changed) FollowRigidly(start, end, moved, false);
				return;
			}

			if (!changed && HasTeleported(start, end, hasEnd))
			{
				// оба крепления перенеслись вместе — форма шланга сохраняется; врозь — ставим его заново
				if (MovedTogether(start, end, hasEnd)) FollowRigidly(start, end, true, true);
				else ResetSimulation(start, end, hasEnd, settings);
				WakeUp();
				return;
			}

			if (optimize && !changed && UpdateCulling())
			{
				FollowRigidly(start, end, moved, true);
				return;
			}
			if (_culled)
			{
				_culled = false;
				WakeUp();
				// пока шланг не считался, крепления разошлись или сошлись — форма уже неверная
				if (_simulation.LengthError > MaxResumeLengthError)
				{
					ResetSimulation(start, end, hasEnd, settings);
					return;
				}
			}

			if (_asleep)
			{
				if (optimize && !moved && !ShouldWakeByCollision(settings))
				{
					if (IsOutputDisturbed()) Write();
					return;
				}
				WakeUp();
			}

			_simulation.Step(deltaTime, start, end, hasEnd, settings);
			if (!_simulation.IsValid)
			{
				ResetSimulation(start, end, hasEnd, settings);
				return;
			}
			Write();
			if (optimize) UpdateSleep(deltaTime, moved, settings);
		}

		private void ResetSimulation(HosePose start, HosePose end, bool hasEnd, in HoseSettings settings)
		{
			_needsReset = false;
			_culled = false;
			WakeUp();
			_simulation.Reset(start, end, hasEnd, settleTime, settings);
			Write();
		}

		private void FollowRigidly(HosePose start, HosePose end, bool moved, bool clearVelocity)
		{
			if (moved) _simulation.Carry(start, end, clearVelocity);
			if (moved || IsOutputDisturbed()) Write();
		}

		private void Write()
		{
			_frames.Update(_simulation, twist);
			WriteOutput(_simulation.Points, _frames.Rotations);
		}

		// ---------- Крепления ----------

		private Transform StartTarget => startAnchor.Target != null ? startAnchor.Target : DefaultAnchor;

		private HosePose GetStartPose() =>
			startAnchor.GetPose(StartTarget, startAnchor.Target == null || startAnchor.Exit == HoseExit.RestPose, false);

		private static bool HasMoved(HosePose from, HosePose to) =>
			(to.Position - from.Position).sqrMagnitude > MoveDistance * MoveDistance
			|| Quaternion.Angle(from.Rotation, to.Rotation) > MoveAngle;

		private bool HasTeleported(HosePose start, HosePose end, bool hasEnd) =>
			Vector3.Distance(start.Position, _simulation.Start.Position) > teleportDistance
			|| (hasEnd && Vector3.Distance(end.Position, _simulation.End.Position) > teleportDistance);

		private bool MovedTogether(HosePose start, HosePose end, bool hasEnd)
		{
			if (!hasEnd) return true;
			HosePose oldStart = _simulation.Start;
			Vector3 offset = Quaternion.Inverse(oldStart.Rotation) * (_simulation.End.Position - oldStart.Position);
			Vector3 expected = start.Position + start.Rotation * offset;
			return Vector3.Distance(expected, end.Position) < _simulation.Length * 0.1f;
		}

		private HoseSettings GetSettings() => new HoseSettings
		{
			Gravity = Physics.gravity * gravity,
			Damping = damping,
			BendStiffness = bendStiffness,
			ShapeMemory = shapeMemory,
			AnchorStiffness = anchorStiffness,
			Iterations = iterations,
			Inertia = inertia,
			Collisions = collisions,
			Radius = collisionRadius,
			Friction = friction,
			Layers = collisionLayers,
			IgnoredColliders = ignoredColliders
		};

		// ---------- Оптимизация ----------

		private bool UpdateCulling()
		{
			bool culled = !IsVisible;
			if (!culled)
			{
				Camera view = Camera.main;
				culled = view != null
				         && _simulation.CalculateBounds().SqrDistance(view.transform.position) > maxDistance * maxDistance;
			}
			if (culled) _culled = true;
			return culled;
		}

		private void UpdateSleep(float deltaTime, bool moved, in HoseSettings settings)
		{
			if (moved || _simulation.MaxSpeed > sleepSpeed)
			{
				_stillTime = 0f;
				return;
			}
			_stillTime += deltaTime;
			if (_stillTime < SleepDelay) return;

			_asleep = true;
			if (settings.Collisions) _simulation.Collision.WatchSurroundings(_simulation.CalculateBounds(), settings);
		}

		private bool ShouldWakeByCollision(in HoseSettings settings)
		{
			if (!settings.Collisions || Time.time < _nextWakeCheck) return false;
			_nextWakeCheck = Time.time + WakeCheckInterval;
			return _simulation.Collision.SurroundingsChanged(settings);
		}

		// ---------- Исходная поза ----------

		private static void GetRestPoses(Vector3[] points, out Quaternion[] rotations, out HosePose start, out HosePose end)
		{
			int last = points.Length - 1;
			Vector3 direction = points[1] - points[0];
			Vector3 up = Mathf.Abs(direction.normalized.y) > 0.99f ? Vector3.forward : Vector3.up;
			rotations = new Quaternion[points.Length];
			HoseFrames.Transport(points, Quaternion.LookRotation(direction, up), rotations);
			start = new HosePose(points[0], rotations[0]);
			end = new HosePose(points[last], rotations[last]);
		}

		// ---------- Редактор ----------

#if UNITY_EDITOR
		// Пустые объекты точно на концах шланга, синяя стрелка смотрит наружу из крепления. Дальше их нужно
		// перетащить в иерархии на то, к чему шланг прикреплён
		[ContextMenu("Создать крепления на концах")]
		private void CreateAnchors()
		{
			List<Vector3> rest = new List<Vector3>();
			if (!TryGetRestPoints(rest, out string error))
			{
				Debug.LogWarning($"{name}: крепления не созданы — {error}", this);
				return;
			}

			GetRestPoses(rest.ToArray(), out _, out HosePose start, out HosePose end);
			UnityEditor.Undo.RecordObject(this, "Create Hose Anchors");
			if (startAnchor.Target == null) CreateAnchor(startAnchor, "Hose_Start", start.Position, start.Rotation);
			if (endAnchor.Target == null)
				CreateAnchor(endAnchor, "Hose_End", end.Position, Quaternion.LookRotation(-end.Forward, end.Rotation * Vector3.up));
			UnityEditor.EditorUtility.SetDirty(this);
			UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(this);
		}

		private void CreateAnchor(HoseAnchor anchor, string anchorName, Vector3 position, Quaternion rotation)
		{
			GameObject created = new GameObject($"{name}_{anchorName}");
			created.transform.SetParent(transform, false);
			created.transform.SetPositionAndRotation(position, rotation);
			UnityEditor.Undo.RegisterCreatedObjectUndo(created, "Create Hose Anchors");
			anchor.Target = created.transform;
			anchor.Exit = HoseExit.Forward;
		}

		private void OnDrawGizmos()
		{
			if (alwaysDrawGizmos) DrawHoseGizmos();
		}

		private void OnDrawGizmosSelected()
		{
			if (!alwaysDrawGizmos) DrawHoseGizmos();
		}

		private static readonly List<Vector3> GizmoPoints = new List<Vector3>();

		// Зелёный — считается, серый — спит или не считается (далеко, не виден), красный — крепления дальше длины шланга
		private void DrawHoseGizmos()
		{
			GizmoPoints.Clear();
			if (_simulation != null) GizmoPoints.AddRange(_simulation.Points);
			else if (!TryGetRestPoints(GizmoPoints, out _)) return;

			float length = 0f;
			for (int i = 0; i < GizmoPoints.Count - 1; i++) length += Vector3.Distance(GizmoPoints[i], GizmoPoints[i + 1]);

			bool overstretched = _simulation != null
				? _simulation.IsOverstretched
				: endAnchor.Target != null && Vector3.Distance(StartTarget.position, endAnchor.Target.position) > length;
			Color color = overstretched ? Color.red : _asleep || _culled ? Color.gray : Color.green;
			float dot = length / GizmoPoints.Count * 0.12f;

			for (int i = 0; i < GizmoPoints.Count; i++)
			{
				Gizmos.color = color;
				if (i < GizmoPoints.Count - 1) Gizmos.DrawLine(GizmoPoints[i], GizmoPoints[i + 1]);
				if (_simulation != null && _simulation.IsPinned(i)) Gizmos.color = Color.yellow;
				Gizmos.DrawSphere(GizmoPoints[i], dot);
				if (!collisions) continue;
				Gizmos.color = new Color(0f, 0.8f, 1f, 0.6f);
				Gizmos.DrawWireSphere(GizmoPoints[i], collisionRadius);
			}

			if (startAnchor.Target != null) DrawAnchorGizmo(startAnchor, false, length);
			if (endAnchor.Target != null) DrawAnchorGizmo(endAnchor, true, length);
		}

		// точка крепления и стрелка — куда из неё выходит шланг
		private void DrawAnchorGizmo(HoseAnchor anchor, bool isEnd, float length)
		{
			bool useRest = anchor.Exit == HoseExit.RestPose;
			Gizmos.color = Color.yellow;
			// до запуска исходная поза ещё не запомнена, направление рисовать не по чему
			if (useRest && _simulation == null)
			{
				Gizmos.DrawWireSphere(anchor.Target.position, length * 0.02f);
				return;
			}

			HosePose pose = anchor.GetPose(anchor.Target, useRest, isEnd);
			Vector3 exit = isEnd ? -pose.Forward : pose.Forward;
			Vector3 side = pose.Rotation * Vector3.right;
			Vector3 tip = pose.Position + exit * (length * 0.12f);
			Gizmos.DrawWireSphere(pose.Position, length * 0.02f);
			Gizmos.DrawLine(pose.Position, tip);
			Gizmos.DrawLine(tip, tip - (exit + side) * (length * 0.025f));
			Gizmos.DrawLine(tip, tip - (exit - side) * (length * 0.025f));
		}
#endif
	}
}
