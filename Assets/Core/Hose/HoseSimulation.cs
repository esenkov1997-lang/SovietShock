using System.Collections.Generic;
using UnityEngine;

namespace Hoses
{
	// Положение конца шланга в мире. Ось Z поворота смотрит ВДОЛЬ шланга от начала к концу —
	// у начала это "наружу из крепления", у конца "внутрь крепления"
	public struct HosePose
	{
		public Vector3 Position;
		public Quaternion Rotation;

		public HosePose(Vector3 position, Quaternion rotation)
		{
			Position = position;
			Rotation = rotation;
		}

		public Vector3 Forward => Rotation * Vector3.forward;

		public static HosePose Lerp(HosePose a, HosePose b, float t) =>
			new HosePose(Vector3.Lerp(a.Position, b.Position, t), Quaternion.Slerp(a.Rotation, b.Rotation, t));
	}

	public struct HoseSettings
	{
		public Vector3 Gravity;
		public float Damping;
		public float BendStiffness;
		public float ShapeMemory;
		public float AnchorStiffness;
		public int Iterations;
		public float Inertia;

		public bool Collisions;
		public float Radius;
		public float Friction;
		public LayerMask Layers;
		public IReadOnlyList<Collider> IgnoredColliders;
	}

	// Ядро физики шланга: цепочка точек на Verlet-интеграции. Ничего не знает ни о костях, ни о мешах — на входе
	// положения креплений, на выходе точки (Points). Вывод на кости — BoneHose, порядок кадра — HosePhysics.
	//
	// Физика идёт шагами строго одной длины (1/240 с), сколько бы ни длился кадр. Это важно: форма покоя жёсткого шланга
	// немного зависит от длины шага, и при шаге "по кадру" шланг дрожал бы от обычных колебаний FPS.
	// Остаток времени кадра, на который целого шага не хватило, переходит в следующий кадр, а показанная форма
	// сглаживается между двумя последними шагами и переносится точно в текущие крепления — отставания от них нет.
	public class HoseSimulation
	{
		private const float SubstepTime = 1f / 240f;
		// длиннее этого кадр не досчитываем (подвисание) — шланг просто чуть "замедлится", а не взорвётся
		private const float MaxFrameTime = 0.1f;
		private const float MaxPointSpeed = 20f;
		// быстрее этого крепление уносит шланг с собой жёстко: резкий рывок камеры не должен хлестать шлангом
		private const float MaxInertiaSpeed = 10f;
		private const float MaxInertiaAngularSpeed = 720f;
		// скорость, с которой точку может вытолкнуть из коллайдера (без "выстрела" при глубоком пересечении)
		private const float MaxPushOutSpeed = 0.5f;
		private const float SettleFrame = 1f / 60f;
		private const float SettleDamping = 6f;
		// ниже этой скорости (м/с) шланг при появлении считается успокоившимся, дальше можно не считать
		private const float SettledSpeed = 0.005f;
		private const int SettledFrames = 20;
		// дальше этого от точки отсчёта она переносится к шлангу, м
		private const float MaxOriginDistance = 16f;
		// жёстче этого за подшаг не решить: изгиб начал бы спорить с длиной, и шланг задрожал бы
		private const float MinBendCompliance = 0.01f * SubstepTime * SubstepTime;
		// внутреннее трение самого жёсткого шланга (1/с): гасит волны вдоль него, но не раскачивание целиком
		private const float MaxInternalDamping = 30f;
		private const int MaxFinalLengthPasses = 6;
		private const float LengthTolerance = 0.002f;
		// отрезок растянут сильнее и дольше этого — его точка застряла за препятствием, её надо пропустить обратно
		private const float StuckStretch = 1.5f;
		private const float StuckTime = 0.25f;
		// на сколько свободных точек от крепления распространяется его дополнительная жёсткость
		private const int AnchorStiffnessPoints = 3;

		private readonly int _count;
		private readonly float[] _lengths;
		private readonly float[] _along;
		private readonly Vector3[] _restFromStart;
		private readonly Vector3[] _restFromEnd;
		// изгиб исходной формы в каждой точке — в осях начала и в осях конца
		private readonly Vector3[] _restBendFromStart;
		private readonly Vector3[] _restBendFromEnd;
		private readonly Vector3[] _bendTargets;
		// доворот исходной формы вокруг оси крепления: крепление могли поставить с любым креном
		private Quaternion _startRoll = Quaternion.identity;
		private Quaternion _endRoll = Quaternion.identity;

		// Расчёт идёт относительно _origin рядом со шлангом: вдали от нуля сцены точности float не хватает на
		// миллиметровые шаги, и шланг дрожал бы. Наружу (Points, Start, End) отдаются мировые координаты
		private Vector3 _origin;
		private readonly Vector3[] _worldPoints;
		private readonly Vector3[] _points;
		private readonly Vector3[] _previous;
		private readonly Vector3[] _steps;
		private readonly bool[] _pinned;
		private readonly bool[] _skipContacts;
		private readonly float[] _bendCompliance;
		private readonly Vector3[] _bendForce;
		private readonly Vector3[] _directions;
		private readonly float[] _upper;
		private readonly float[] _tension;
		private readonly HoseCollision _collision;

		private HosePose _start;
		private HosePose _end;
		private bool _hasEnd;
		// сколько времени накопилось, но ещё не просчитано: физика (_start, _end, _points) отстаёт от кадра на него
		private float _pendingTime;
		private bool _taut;
		private readonly Vector3[] _shown;
		// точки до последнего шага, перенесённые в его крепления
		private readonly Vector3[] _beforeStep;
		// крепления текущего кадра, мировые координаты
		private HosePose _shownStart;
		private HosePose _shownEnd;
		private float _stuckTime;

		public Vector3[] Points => _worldPoints;
		public int Count => _count;
		public float Length { get; }
		// 0 — начало шланга, 1 — конец (по длине)
		public float[] Along => _along;
		public HosePose Start => _shownStart;
		public HosePose End => _shownEnd;
		public bool HasEnd => _hasEnd;
		public HoseCollision Collision => _collision;
		// самая быстрая точка в последнем подшаге, м/с
		public float MaxSpeed { get; private set; }

		// restPoints — исходная форма шланга; из неё берутся длины. restStart/restEnd — направления концов в ней
		public HoseSimulation(Vector3[] restPoints, HosePose restStart, HosePose restEnd)
		{
			_count = restPoints.Length;
			_lengths = new float[_count - 1];
			_along = new float[_count];
			_restFromStart = new Vector3[_count];
			_restFromEnd = new Vector3[_count];
			_restBendFromStart = new Vector3[_count];
			_restBendFromEnd = new Vector3[_count];
			_bendTargets = new Vector3[_count];
			_worldPoints = (Vector3[])restPoints.Clone();
			_points = (Vector3[])restPoints.Clone();
			_previous = (Vector3[])restPoints.Clone();
			_beforeStep = (Vector3[])restPoints.Clone();
			_shown = (Vector3[])restPoints.Clone();
			_steps = new Vector3[_count];
			_pinned = new bool[_count];
			_skipContacts = new bool[_count];
			_bendCompliance = new float[_count];
			_bendForce = new Vector3[_count];
			_directions = new Vector3[_count - 1];
			_upper = new float[_count - 1];
			_tension = new float[_count - 1];
			_collision = new HoseCollision(_count);
			_start = restStart;
			_end = restEnd;
			_shownStart = restStart;
			_shownEnd = restEnd;

			float length = 0f;
			for (int i = 0; i < _count - 1; i++)
			{
				_lengths[i] = Vector3.Distance(restPoints[i], restPoints[i + 1]);
				length += _lengths[i];
				_along[i + 1] = length;
			}
			Length = length;
			for (int i = 0; i < _count; i++) _along[i] /= length;

			Quaternion fromStart = Quaternion.Inverse(restStart.Rotation);
			Quaternion fromEnd = Quaternion.Inverse(restEnd.Rotation);
			for (int i = 0; i < _count; i++)
			{
				_restFromStart[i] = fromStart * (restPoints[i] - restStart.Position);
				_restFromEnd[i] = fromEnd * (restPoints[i] - restEnd.Position);
			}
			for (int i = 1; i < _count - 1; i++)
			{
				_restBendFromStart[i] = GetBend(_restFromStart, i);
				_restBendFromEnd[i] = GetBend(_restFromEnd, i);
			}
		}

		public bool IsPinned(int index) => _pinned[index];

		// Ставит шланг между креплениями заново: исходная форма, подогнанная под оба конца, без скорости,
		// и settleTime секунд расчёта "за кадром", чтобы он появился уже провисшим
		public void Reset(HosePose start, HosePose end, bool hasEnd, float settleTime, HoseSettings settings)
		{
			_origin = RoundOrigin(start.Position);
			HosePose worldStart = start;
			HosePose worldEnd = end;
			start = ToLocal(start);
			end = ToLocal(end);
			_start = start;
			_end = end;
			_hasEnd = hasEnd;
			UpdatePinned();

			_startRoll = Quaternion.identity;
			_endRoll = Quaternion.identity;
			if (hasEnd)
			{
				Vector3 between = end.Position - start.Position;
				_startRoll = FitRoll(_restFromStart[_count - 1], Quaternion.Inverse(start.Rotation) * between);
				_endRoll = FitRoll(_restFromEnd[0], Quaternion.Inverse(end.Rotation) * -between);
			}

			// крошечный изгиб вниз и чуть вбок: идеально прямой сжатый шланг иначе не знает, в какую сторону согнуться
			Vector3 bowDirection = settings.Gravity.normalized + start.Rotation * new Vector3(0.3f, 0.1f, 0f);

			for (int i = 0; i < _count; i++)
			{
				Vector3 point = start.Position + start.Rotation * (_startRoll * _restFromStart[i]);
				if (hasEnd)
				{
					Vector3 fromEnd = end.Position + end.Rotation * (_endRoll * _restFromEnd[i]);
					point = Vector3.Lerp(point, fromEnd, Mathf.SmoothStep(0f, 1f, _along[i]));
				}
				float bow = Mathf.Sin(_along[i] * Mathf.PI) * Length * 0.005f;
				_points[i] = point + bowDirection * bow;
			}
			PlacePinned(_points, _start, _end);
			if (settings.Collisions) _collision.KeepReachable(_points, _pinned, _hasEnd, _origin, settings);
			ClearVelocity();
			_pendingTime = 0f;
			UpdateWorldPoints(start, end);

			if (settleTime <= 0f) return;
			settings.Damping = Mathf.Max(settings.Damping, SettleDamping);
			int frames = Mathf.CeilToInt(settleTime / SettleFrame);
			int calmFrames = 0;
			for (int i = 0; i < frames && calmFrames < SettledFrames; i++)
			{
				Step(SettleFrame, worldStart, worldEnd, hasEnd, settings);
				calmFrames = MaxSpeed < SettledSpeed ? calmFrames + 1 : 0;
			}
			ClearVelocity();
			UpdateWorldPoints(ToLocal(worldStart), ToLocal(worldEnd));
		}

		// Переносит шланг вслед за креплениями целиком, без физики: телепорт, пауза, шланг вне экрана
		public void Carry(HosePose start, HosePose end, bool clearVelocity)
		{
			start = ToLocal(start);
			end = ToLocal(end);
			for (int i = 0; i < _count; i++)
			{
				_points[i] = CarryPoint(_points[i], _along[i], start, end);
				_previous[i] = CarryPoint(_previous[i], _along[i], start, end);
				_beforeStep[i] = CarryPoint(_beforeStep[i], _along[i], start, end);
			}
			_start = start;
			_end = end;
			PlacePinned(_points, _start, _end);
			if (clearVelocity) ClearVelocity();
			UpdateWorldPoints(start, end);
			MoveOrigin();
		}

		public void Step(float deltaTime, HosePose start, HosePose end, bool hasEnd, in HoseSettings settings)
		{
			if (deltaTime <= 0f) return;
			start = ToLocal(start);
			end = ToLocal(end);
			if (hasEnd != _hasEnd)
			{
				if (hasEnd) _end = end;
				_hasEnd = hasEnd;
				UpdatePinned();
			}

			float time = Mathf.Min(_pendingTime + deltaTime, MaxFrameTime);
			// крошечная добавка — чтобы ошибка округления не откладывала целый шаг на следующий кадр
			int substeps = Mathf.FloorToInt(time / SubstepTime + 0.001f);
			_pendingTime = Mathf.Max(0f, time - substeps * SubstepTime);

			if (substeps > 0)
			{
				UpdateBendCompliance(settings);
				if (settings.Collisions) _collision.FindColliders(CalculateSweptBounds(time, start, end), settings);

				// крепления внутри кадра движутся плавно, от положения последнего шага к текущему
				HosePose fromStart = _start;
				HosePose fromEnd = _end;
				for (int s = 1; s <= substeps; s++)
				{
					float t = Mathf.Min(1f, s * SubstepTime / time);
					Substep(SubstepTime, HosePose.Lerp(fromStart, start, t), HosePose.Lerp(fromEnd, end, t), settings);
				}
			}
			UpdateWorldPoints(start, end);
			MoveOrigin();
		}

		// Концы дальше друг от друга, чем длина шланга: растяжение неизбежно, нужно двигать крепления
		public bool IsOverstretched =>
			_hasEnd && Vector3.Distance(_shownStart.Position, _shownEnd.Position) > Length * 1.001f;

		// Насколько текущая длина отличается от исходной, доля (0.01 = 1%)
		public float LengthError
		{
			get
			{
				float length = 0f;
				for (int i = 0; i < _count - 1; i++) length += Vector3.Distance(_points[i], _points[i + 1]);
				return Mathf.Abs(length / Length - 1f);
			}
		}

		public bool IsValid
		{
			get
			{
				for (int i = 0; i < _count; i++)
				{
					float sum = _points[i].x + _points[i].y + _points[i].z;
					if (float.IsNaN(sum) || float.IsInfinity(sum)) return false;
				}
				return true;
			}
		}

		public Bounds CalculateBounds()
		{
			Bounds bounds = new Bounds(_worldPoints[0], Vector3.zero);
			for (int i = 1; i < _count; i++) bounds.Encapsulate(_worldPoints[i]);
			return bounds;
		}

		// ---------- Подшаг ----------

		private void Substep(float h, HosePose start, HosePose end, in HoseSettings settings)
		{
			if (settings.Collisions) UpdateSkippedContacts(h);
			Integrate(h, start, end, settings);
			_start = start;
			_end = end;
			PlacePinned(_points, _start, _end);

			if (settings.Collisions) _collision.FindContacts(_previous, _points, _skipContacts, _origin, settings);

			for (int i = 0; i < _count; i++) _bendForce[i] = Vector3.zero;
			UpdateBendTargets(settings.ShapeMemory);
			for (int iteration = 0; iteration < settings.Iterations; iteration++)
			{
				// направление прохода по изгибу чередуется, чтобы ошибка не копилась у одного конца.
				// Длина решается после изгиба: не растягиваться важнее, чем держать форму
				bool forward = (iteration & 1) == 0;
				SolveBending(h, forward);
				if (settings.Collisions) _collision.SolveContacts(_points, false);
				SolveLengths(_points);
			}
			if (settings.Collisions) _collision.ApplyFriction(_points, _previous, settings.Friction, MaxPushOutSpeed * h, true);
			// последнее слово — за длиной: игрок может упереться в натянутый шланг, но не растянуть его
			for (int pass = 0; pass < MaxFinalLengthPasses && SolveLengths(_points) > LengthTolerance; pass++) { }
			_taut = _hasEnd && StraightenIfTaut();

			if (settings.Collisions)
			{
				_collision.SolveContacts(_points, true);
				_collision.ApplyFriction(_points, _previous, settings.Friction, MaxPushOutSpeed * h, false);
			}

			UpdateMaxSpeed(h);
		}

		// Закреплённым точкам столкновения не нужны. Застрявшая точка (стена между ней и соседями) временно проходит
		// сквозь препятствие: иначе шланг остался бы растянутым навсегда
		private void UpdateSkippedContacts(float h)
		{
			bool release = _stuckTime > StuckTime;
			bool stuck = false;
			for (int i = 0; i < _count; i++) _skipContacts[i] = _pinned[i];
			for (int i = 0; i < _count - 1; i++)
			{
				if ((_points[i + 1] - _points[i]).sqrMagnitude < _lengths[i] * _lengths[i] * StuckStretch * StuckStretch) continue;
				stuck = true;
				if (!release) break;
				_skipContacts[i] = true;
				_skipContacts[i + 1] = true;
			}
			_stuckTime = stuck && !IsOverstretched ? _stuckTime + h : 0f;
		}

		private void Integrate(float h, HosePose start, HosePose end, in HoseSettings settings)
		{
			AnchorMotion startMotion = new AnchorMotion(_start, start, settings.Inertia, h);
			AnchorMotion endMotion = new AnchorMotion(_end, end, settings.Inertia, h);
			float keep = Mathf.Exp(-settings.Damping * h);
			Vector3 gravityStep = settings.Gravity * (h * h);
			float maxStep = MaxPointSpeed * h;

			for (int i = 0; i < _count; i++)
			{
				float along = _hasEnd ? _along[i] : 0f;
				// carried — куда точку унесло крепление без инерции; full — куда унесло бы, будь шланг твёрдым
				Vector3 carried = Vector3.Lerp(startMotion.Carried(_points[i]), endMotion.Carried(_points[i]), along);
				Vector3 carriedPrevious = Vector3.Lerp(startMotion.Carried(_previous[i]), endMotion.Carried(_previous[i]), along);
				Vector3 full = Vector3.Lerp(startMotion.Full(_points[i]), endMotion.Full(_points[i]), along);

				// затухание — относительно креплений, а не мира: на бегу шланг не сносит назад "ветром"
				Vector3 anchorStep = full - carried;
				Vector3 step = carried - carriedPrevious;
				_steps[i] = _pinned[i] ? anchorStep : anchorStep + (step - anchorStep) * keep + gravityStep;
				_previous[i] = carried;
				_beforeStep[i] = full;
			}

			float stiffness = settings.BendStiffness;
			float smoothing = 1f - Mathf.Exp(-MaxInternalDamping * stiffness * stiffness * h);
			for (int i = 0; i < _count; i++)
			{
				Vector3 step = _steps[i];
				if (!_pinned[i] && i < _count - 1)
					step = Vector3.Lerp(step, (_steps[i - 1] + _steps[i + 1]) * 0.5f, smoothing);
				_points[i] = _previous[i] + Vector3.ClampMagnitude(step, maxStep);
			}
		}

		// Длины всех отрезков сразу, а не по одному: цепочка даёт трёхдиагональную систему, она решается прогонкой за один
		// проход. Поэтому шланг не растягивается ни от рывков, ни от большой жёсткости, сколько бы ни было костей
		// Возвращает наибольшую ошибку длины отрезка (доля), которая была до решения
		private float SolveLengths(Vector3[] points)
		{
			float maxError = 0f;
			// без небольшой добавки система вырождается, когда шланг натянут в прямую линию
			const float softness = 0.001f;
			int segments = _count - 1;
			for (int i = 0; i < segments; i++)
			{
				Vector3 delta = points[i + 1] - points[i];
				float distance = delta.magnitude;
				_directions[i] = distance > 1e-6f ? delta / distance : _start.Forward;
				_tension[i] = distance - _lengths[i];
				maxError = Mathf.Max(maxError, Mathf.Abs(_tension[i]) / _lengths[i]);
			}

			for (int i = 0; i < segments; i++)
			{
				float weightA = _pinned[i] ? 0f : 1f;
				float weightB = _pinned[i + 1] ? 0f : 1f;
				float diagonal = weightA + weightB + softness;
				if (i > 0)
				{
					float lower = -weightA * Vector3.Dot(_directions[i - 1], _directions[i]);
					diagonal -= lower * _upper[i - 1];
					_tension[i] -= lower * _tension[i - 1];
				}
				_tension[i] /= diagonal;
				_upper[i] = i < segments - 1 ? -weightB * Vector3.Dot(_directions[i], _directions[i + 1]) / diagonal : 0f;
			}
			for (int i = segments - 2; i >= 0; i--) _tension[i] -= _upper[i] * _tension[i + 1];

			for (int i = 0; i < _count; i++)
			{
				if (_pinned[i]) continue;
				Vector3 correction = Vector3.zero;
				if (i < segments) correction += _directions[i] * _tension[i];
				if (i > 0) correction -= _directions[i - 1] * _tension[i - 1];
				points[i] += Vector3.ClampMagnitude(correction, _lengths[Mathf.Min(i, segments - 1)] * 0.5f);
			}
			return maxError;
		}

		// Изгиб (XPBD): каждая точка стремится занять относительно соседей то же место, что в исходной форме (при
		// ShapeMemory = 0 — встать на прямую между ними). Жёсткость задана в физических единицах,
		// поэтому не меняется от числа итераций и длины подшага
		private void SolveBending(float h, bool forward)
		{
			for (int n = 1; n < _count - 1; n++)
			{
				int i = forward ? n : _count - 1 - n;
				if (_bendCompliance[i] <= 0f) continue;

				float gradientA = GetBendWeight(i);
				float gradientB = 1f - gradientA;

				float weightA = _pinned[i - 1] ? 0f : 1f;
				float weightB = _pinned[i + 1] ? 0f : 1f;
				float weight = _pinned[i] ? 0f : 1f;
				float sum = weight + weightA * gradientA * gradientA + weightB * gradientB * gradientB;
				if (sum == 0f) continue;

				Vector3 bend = GetBend(_points, i) - _bendTargets[i];
				float compliance = _bendCompliance[i] / (h * h);
				// усилие — вектор: направление изгиба между итерациями может перевернуться
				Vector3 correction = -(bend + compliance * _bendForce[i]) / (sum + compliance);
				_bendForce[i] += correction;

				_points[i] += correction * weight;
				_points[i - 1] -= correction * (gradientA * weightA);
				_points[i + 1] -= correction * (gradientB * weightB);
			}
		}

		// Крепления разошлись на всю длину шланга: форма у него одна — прямая. Растяжение (если они ещё дальше)
		// раскладывается поровну, решать длины тут уже нечем
		private bool StraightenIfTaut()
		{
			int first = _pinned[1] ? 1 : 0;
			int last = _pinned[_count - 2] ? _count - 2 : _count - 1;
			float from = _along[first];
			float free = _along[last] - from;
			if (free <= 0f || Vector3.Distance(_points[first], _points[last]) < free * Length) return false;

			for (int i = first + 1; i < last; i++)
			{
				_points[i] = Vector3.Lerp(_points[first], _points[last], (_along[i] - from) / free);
				_previous[i] = _points[i];
			}
			return true;
		}

		// ---------- Точка отсчёта ----------

		private HosePose ToLocal(HosePose pose) => new HosePose(pose.Position - _origin, pose.Rotation);
		private HosePose ToWorld(HosePose pose) => new HosePose(pose.Position + _origin, pose.Rotation);

		// целые метры складываются и вычитаются без ошибок округления
		private static Vector3 RoundOrigin(Vector3 position) => Vector3Int.RoundToInt(position);

		private void MoveOrigin()
		{
			if (_start.Position.sqrMagnitude < MaxOriginDistance * MaxOriginDistance) return;
			Vector3 shift = RoundOrigin(_start.Position);
			_origin += shift;
			_start.Position -= shift;
			_end.Position -= shift;
			for (int i = 0; i < _count; i++)
			{
				_points[i] -= shift;
				_previous[i] -= shift;
				_beforeStep[i] -= shift;
			}
		}

		// То, что видит игрок: форма между двумя последними шагами, перенесённая в крепления этого кадра
		private void UpdateWorldPoints(HosePose start, HosePose end)
		{
			float blend = Mathf.Clamp01(_pendingTime / SubstepTime);
			for (int i = 0; i < _count; i++)
				_shown[i] = CarryPoint(Vector3.Lerp(_beforeStep[i], _points[i], blend), _along[i], start, end);
			PlacePinned(_shown, start, end);

			// при очень резком повороте перенос и сглаживание искажают форму — длина восстанавливается и для показа
			if (!_taut)
			{
				for (int pass = 0; pass < MaxFinalLengthPasses && SolveLengths(_shown) > LengthTolerance; pass++) { }
			}
			for (int i = 0; i < _count; i++) _worldPoints[i] = _shown[i] + _origin;

			_shownStart = ToWorld(start);
			_shownEnd = ToWorld(end);
		}

		// ---------- Исходная форма ----------

		// доля предыдущей точки на прямой между соседями (отрезки могут быть разной длины)
		private float GetBendWeight(int index) => _lengths[index] / (_lengths[index - 1] + _lengths[index]);

		// насколько точка отклонена от прямой между соседями
		private Vector3 GetBend(Vector3[] points, int index)
		{
			float weight = GetBendWeight(index);
			return points[index] - (points[index - 1] * weight + points[index + 1] * (1f - weight));
		}

		// Какой изгиб держит жёсткость. Исходная форма привязана к креплениям, а не к самому шлангу: у начала она
		// поворачивается вместе с началом, у конца — с концом. Поэтому силы не гоняются за шлангом и не раскачивают его
		private void UpdateBendTargets(float shapeMemory)
		{
			Quaternion byStart = _start.Rotation * _startRoll;
			Quaternion byEnd = _end.Rotation * _endRoll;
			for (int i = 1; i < _count - 1; i++)
			{
				Vector3 target = byStart * _restBendFromStart[i];
				if (_hasEnd) target = Vector3.Lerp(target, byEnd * _restBendFromEnd[i], _along[i]);
				_bendTargets[i] = target * shapeMemory;
			}
		}

		// Доворот вокруг оси Z, при котором исходная форма смотрит на другое крепление. Оба направления — в осях крепления
		private Quaternion FitRoll(Vector3 restDirection, Vector3 direction)
		{
			restDirection.z = 0f;
			direction.z = 0f;
			// другой конец почти на оси — по нему крен не определить
			float min = Length * 0.05f;
			if (restDirection.magnitude < min || direction.magnitude < min) return Quaternion.identity;
			return Quaternion.AngleAxis(Vector3.SignedAngle(restDirection, direction, Vector3.forward), Vector3.forward);
		}

		// ---------- Подготовка ----------

		// Ползунок 0..1 → податливость. Отсчёт — от длины шланга, поэтому одно и то же значение одинаково выглядит
		// на коротком шланге оружия и на длинном кабеле и не зависит от числа костей
		private void UpdateBendCompliance(in HoseSettings settings)
		{
			for (int i = 1; i < _count - 1; i++)
			{
				float stiffness = settings.BendStiffness;
				stiffness = Mathf.Max(stiffness, settings.AnchorStiffness * AnchorFalloff(i - 1));
				if (_hasEnd) stiffness = Mathf.Max(stiffness, settings.AnchorStiffness * AnchorFalloff(_count - 2 - i));

				if (stiffness <= 0f)
				{
					_bendCompliance[i] = 0f;
					continue;
				}
				float segment = (_lengths[i - 1] + _lengths[i]) * 0.5f;
				float rigidity = 9.81f * Length * Length * Length * Mathf.Pow(10f, Mathf.Lerp(-4f, 0f, stiffness));
				_bendCompliance[i] = Mathf.Max(MinBendCompliance, segment * segment * segment * segment / (4f * rigidity));
			}
		}

		private static float AnchorFalloff(int distance) => Mathf.Clamp01(1f - (float)distance / AnchorStiffnessPoints);

		// У крепления закреплены две точки: сама точка и следующая за ней — они задают направление выхода.
		// На очень короткой цепочке на это не хватает точек, тогда держим только концы
		private void UpdatePinned()
		{
			bool pinDirection = _count >= (_hasEnd ? 5 : 3);
			for (int i = 0; i < _count; i++)
			{
				bool atStart = i == 0 || (i == 1 && pinDirection);
				bool atEnd = _hasEnd && (i == _count - 1 || (i == _count - 2 && pinDirection));
				_pinned[i] = atStart || atEnd;
			}
		}

		private void PlacePinned(Vector3[] points, HosePose start, HosePose end)
		{
			points[0] = start.Position;
			if (_pinned[1]) points[1] = start.Position + start.Forward * _lengths[0];
			if (!_hasEnd) return;
			points[_count - 1] = end.Position;
			if (_pinned[_count - 2]) points[_count - 2] = end.Position - end.Forward * _lengths[_count - 2];
		}

		private void ClearVelocity()
		{
			for (int i = 0; i < _count; i++)
			{
				_previous[i] = _points[i];
				_beforeStep[i] = _points[i];
			}
			MaxSpeed = 0f;
		}

		private void UpdateMaxSpeed(float h)
		{
			float max = 0f;
			for (int i = 0; i < _count; i++)
			{
				if (!_pinned[i]) max = Mathf.Max(max, (_points[i] - _previous[i]).sqrMagnitude);
			}
			MaxSpeed = Mathf.Sqrt(max) / h;
		}

		private Bounds CalculateSweptBounds(float time, HosePose start, HosePose end)
		{
			Bounds bounds = CalculateBounds();
			bounds.Encapsulate(start.Position + _origin);
			if (_hasEnd) bounds.Encapsulate(end.Position + _origin);
			bounds.Expand(2f * MaxSpeed * time);
			return bounds;
		}

		private Vector3 CarryPoint(Vector3 point, float along, HosePose start, HosePose end)
		{
			Vector3 byStart = start.Position + start.Rotation * (Quaternion.Inverse(_start.Rotation) * (point - _start.Position));
			if (!_hasEnd) return byStart;
			Vector3 byEnd = end.Position + end.Rotation * (Quaternion.Inverse(_end.Rotation) * (point - _end.Position));
			return Vector3.Lerp(byStart, byEnd, along);
		}

		// Движение крепления за подшаг: полное и та его часть, которая переносит шланг без инерции
		private readonly struct AnchorMotion
		{
			private readonly Vector3 _origin;
			private readonly Vector3 _move;
			private readonly Quaternion _turn;
			private readonly Vector3 _carriedMove;
			private readonly Quaternion _carriedTurn;

			public AnchorMotion(HosePose from, HosePose to, float inertia, float h)
			{
				_origin = from.Position;
				_move = to.Position - from.Position;
				_turn = to.Rotation * Quaternion.Inverse(from.Rotation);

				float distance = _move.magnitude;
				float moveInertia = Limit(inertia, distance, MaxInertiaSpeed * h);
				float turnInertia = Limit(inertia, Quaternion.Angle(from.Rotation, to.Rotation), MaxInertiaAngularSpeed * h);
				_carriedMove = _move * (1f - moveInertia);
				_carriedTurn = Quaternion.Slerp(Quaternion.identity, _turn, 1f - turnInertia);
			}

			public Vector3 Full(Vector3 point) => _origin + _move + _turn * (point - _origin);
			public Vector3 Carried(Vector3 point) => _origin + _carriedMove + _carriedTurn * (point - _origin);

			private static float Limit(float inertia, float amount, float max) =>
				amount * inertia > max ? max / amount : inertia;
		}
	}
}
