using System;
using UnityEngine;

namespace Hoses
{
	// Куда смотрит шланг, выходя из крепления
	public enum HoseExit
	{
		Forward,
		Back,
		Up,
		Down,
		Right,
		Left,
		RestPose
	}

	// Крепление одного конца шланга
	[Serializable]
	public class HoseAnchor
	{
		[Tooltip("Объект или кость, к которой прикреплён этот конец")]
		public Transform Target;
		[Tooltip("Какой осью объекта шланг выходит наружу. Forward — синяя стрелка (Z). Конец встаёт точно в точку объекта.\n" +
			"Rest Pose — оставить конец там, где он стоит относительно объекта в исходной позе (удобно для кости той же модели)")]
		public HoseExit Exit = HoseExit.Forward;

		private Vector3 _restPosition;
		private Quaternion _restRotation = Quaternion.identity;

		// запоминает исходное положение конца относительно крепления — для режима Rest Pose
		public void CaptureRest(Transform target, HosePose rest)
		{
			Quaternion inverse = Quaternion.Inverse(target.rotation);
			_restPosition = inverse * (rest.Position - target.position);
			_restRotation = inverse * rest.Rotation;
		}

		// isEnd — конец шланга: туда шланг не выходит, а входит, поэтому направление обратное
		public HosePose GetPose(Transform target, bool useRest, bool isEnd)
		{
			target.GetPositionAndRotation(out Vector3 position, out Quaternion rotation);
			if (useRest) return new HosePose(position + rotation * _restPosition, rotation * _restRotation);

			Vector3 exit = GetExitAxis(Exit);
			Vector3 up = Mathf.Abs(exit.y) > 0.5f ? Vector3.forward : Vector3.up;
			return new HosePose(position, rotation * Quaternion.LookRotation(isEnd ? -exit : exit, up));
		}

		private static Vector3 GetExitAxis(HoseExit exit)
		{
			switch (exit)
			{
				case HoseExit.Back: return Vector3.back;
				case HoseExit.Up: return Vector3.up;
				case HoseExit.Down: return Vector3.down;
				case HoseExit.Right: return Vector3.right;
				case HoseExit.Left: return Vector3.left;
				default: return Vector3.forward;
			}
		}
	}
}
