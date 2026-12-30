using UnityEngine;

namespace Hoses
{
	// Повороты вдоль шланга (Z — вдоль шланга) без случайного перекручивания: поворот переносится от точки к точке
	// кратчайшим путём, а разница с поворотом конечного крепления равномерно раскладывается по всей длине.
	// Общая часть для любого вывода: и для костей, и для трубки, построенной скриптом.
	public class HoseFrames
	{
		private readonly Quaternion[] _rotations;
		// скручивание, с которым шланг был поставлен, считается нулевым
		private float _restTwist;
		private bool _restTwistCaptured;
		private float _twist;

		public Quaternion[] Rotations => _rotations;

		public HoseFrames(int count)
		{
			_rotations = new Quaternion[count];
		}

		// twist = false — поворот конечного крепления вокруг оси шланга не передаётся: соседние точки не скручены друг
		// относительно друга, а конец может провернуться в своём креплении
		public void Update(HoseSimulation simulation, bool twist)
		{
			Transport(simulation.Points, simulation.Start.Rotation, _rotations);

			int last = simulation.Count - 1;
			if (!simulation.HasEnd) return;

			Vector3 endDirection = simulation.End.Forward;
			_rotations[last] = Quaternion.FromToRotation(_rotations[last] * Vector3.forward, endDirection) * _rotations[last];

			float raw = Vector3.SignedAngle(_rotations[last] * Vector3.up, simulation.End.Rotation * Vector3.up, endDirection);
			if (!_restTwistCaptured)
			{
				_restTwist = raw;
				_restTwistCaptured = true;
			}
			// ближайший к прошлому кадру угол: при переходе через 180° шланг не должен провернуться рывком
			_twist += Mathf.DeltaAngle(_twist, raw - _restTwist);
			if (!twist) return;

			for (int i = 1; i <= last; i++)
				_rotations[i] *= Quaternion.AngleAxis(_twist * simulation.Along[i], Vector3.forward);
		}

		public static void Transport(Vector3[] points, Quaternion startRotation, Quaternion[] result)
		{
			Quaternion rotation = startRotation;
			for (int i = 0; i < points.Length; i++)
			{
				// у последней точки нет следующего отрезка — она продолжает предыдущий
				if (i < points.Length - 1)
				{
					Vector3 direction = points[i + 1] - points[i];
					if (direction.sqrMagnitude > 1e-12f)
						rotation = (Quaternion.FromToRotation(rotation * Vector3.forward, direction) * rotation).normalized;
				}
				result[i] = rotation;
			}
		}
	}
}
