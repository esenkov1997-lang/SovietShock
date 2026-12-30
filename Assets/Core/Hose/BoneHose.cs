using System.Collections.Generic;
using UnityEngine;

namespace Hoses
{
	// Шланг из skinned mesh с цепочкой костей: двигает и поворачивает кости по точкам физики. Настройки физики —
	// в HosePhysics. Число костей любое (от 3), длина берётся из исходной позы костей.
	// Вешается на корень модели шланга, не на саму кость.
	public class BoneHose : HosePhysics
	{
		private const int MinBones = 3;

		[Header("Кости")]
		[Tooltip("Первая кость цепочки. Остальные находятся сами: каждая следующая — дочерняя предыдущей")]
		[SerializeField] private Transform firstBone;
		[Tooltip("Последняя кость цепочки. Пусто — до самого конца иерархии (вместе с костью _end из Blender)")]
		[SerializeField] private Transform lastBone;

		private Transform[] _bones;
		// поворот кости относительно направления шланга в исходной позе: оси костей из Blender могут быть любыми
		private Quaternion[] _boneOffsets;
		private SkinnedMeshRenderer[] _meshes;
		private bool[] _ownsBounds;
		private float _boundsMargin;
		private Vector3 _writtenPosition;
		private Quaternion _writtenRotation;

		protected override Transform DefaultAnchor =>
			firstBone != null && firstBone.parent != null ? firstBone.parent : transform;

		protected override bool IsVisible
		{
			get
			{
				if (_meshes.Length == 0) return true;
				foreach (SkinnedMeshRenderer mesh in _meshes)
				{
					if (mesh != null && mesh.isVisible) return true;
				}
				return false;
			}
		}

		protected override bool TryGetRestPoints(List<Vector3> points, out string error)
		{
			List<Transform> bones = new List<Transform>();
			if (!TryCollectBones(bones, out error)) return false;

			foreach (Transform bone in bones)
			{
				if (points.Count > 0 && Vector3.Distance(points[points.Count - 1], bone.position) < 1e-5f)
				{
					error = $"кость {bone.name} стоит в той же точке, что и предыдущая";
					points.Clear();
					return false;
				}
				points.Add(bone.position);
			}
			return true;
		}

		protected override void InitializeOutput(Vector3[] points, Quaternion[] rotations)
		{
			List<Transform> bones = new List<Transform>();
			TryCollectBones(bones, out _);
			_bones = bones.ToArray();
			_boneOffsets = new Quaternion[_bones.Length];
			float length = 0f;
			for (int i = 0; i < _bones.Length; i++)
			{
				_boneOffsets[i] = Quaternion.Inverse(rotations[i]) * _bones[i].rotation;
				if (i > 0) length += Vector3.Distance(points[i - 1], points[i]);
			}
			_boundsMargin = length / (_bones.Length - 1);
			CollectMeshes();
		}

		protected override void WriteOutput(Vector3[] points, Quaternion[] rotations)
		{
			// от родителя к детям, иначе сдвиг родителя утащил бы уже поставленные кости
			for (int i = 0; i < _bones.Length; i++)
				_bones[i].SetPositionAndRotation(points[i], rotations[i] * _boneOffsets[i]);

			_bones[_bones.Length / 2].GetPositionAndRotation(out _writtenPosition, out _writtenRotation);
			UpdateBounds(points);
		}

		protected override bool IsOutputDisturbed()
		{
			_bones[_bones.Length / 2].GetPositionAndRotation(out Vector3 position, out Quaternion rotation);
			return (position - _writtenPosition).sqrMagnitude > 1e-8f || Quaternion.Angle(rotation, _writtenRotation) > 0.05f;
		}

		// ---------- Кости ----------

		private bool TryCollectBones(List<Transform> bones, out string error)
		{
			error = null;
			if (firstBone == null)
			{
				error = "не задана первая кость (First Bone)";
				return false;
			}

			Transform last = lastBone != null ? lastBone : FindDeepest(firstBone, out _);
			if (!last.IsChildOf(firstBone))
			{
				error = $"{last.name} не является потомком {firstBone.name} — кости должны идти цепочкой";
				return false;
			}

			for (Transform bone = last; bone != firstBone; bone = bone.parent) bones.Add(bone);
			bones.Add(firstBone);
			bones.Reverse();

			if (bones.Count >= MinBones) return true;
			error = $"в цепочке {bones.Count} кост(и/ей), нужно хотя бы {MinBones}";
			return false;
		}

		// конец самой длинной ветки — на случай, если на кости шланга что-то повешено сбоку
		private static Transform FindDeepest(Transform root, out int depth)
		{
			Transform deepest = root;
			depth = 0;
			foreach (Transform child in root)
			{
				Transform candidate = FindDeepest(child, out int childDepth);
				if (childDepth + 1 <= depth) continue;
				depth = childDepth + 1;
				deepest = candidate;
			}
			return deepest;
		}

		// ---------- Границы меша ----------

		// Меши, которые деформируются этой цепочкой
		private void CollectMeshes()
		{
			HashSet<Transform> chain = new HashSet<Transform>(_bones);
			List<SkinnedMeshRenderer> meshes = new List<SkinnedMeshRenderer>();
			List<bool> ownsBounds = new List<bool>();
			foreach (SkinnedMeshRenderer mesh in transform.root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
			{
				bool uses = false;
				bool onlyChain = true;
				foreach (Transform bone in mesh.bones)
				{
					if (bone == null) continue;
					if (chain.Contains(bone)) uses = true;
					else onlyChain = false;
				}
				if (!uses) continue;

				meshes.Add(mesh);
				ownsBounds.Add(onlyChain);
				// шланг — часть большего меша: его границы по точкам шланга не посчитать, пусть считает Unity
				if (!onlyChain) mesh.updateWhenOffscreen = true;
			}
			_meshes = meshes.ToArray();
			_ownsBounds = ownsBounds.ToArray();
		}

		// Границы меша Unity берёт из исходной позы. Уехавший от неё шланг пропадал бы на краю экрана
		private void UpdateBounds(Vector3[] points)
		{
			for (int m = 0; m < _meshes.Length; m++)
			{
				SkinnedMeshRenderer mesh = _meshes[m];
				if (mesh == null || !_ownsBounds[m] || mesh.updateWhenOffscreen) continue;

				Transform space = mesh.rootBone != null ? mesh.rootBone : mesh.transform;
				Bounds bounds = new Bounds(space.InverseTransformPoint(points[0]), Vector3.zero);
				for (int i = 1; i < points.Length; i++) bounds.Encapsulate(space.InverseTransformPoint(points[i]));
				float scale = Mathf.Max(Mathf.Abs(space.lossyScale.x), 1e-6f);
				bounds.Expand(2f * _boundsMargin / scale);
				mesh.localBounds = bounds;
			}
		}
	}
}
