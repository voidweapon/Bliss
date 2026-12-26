using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Bliss.Base;
using Bliss.Id;
using Bliss.Pool;
using MemoryPack;

namespace Bliss
{
    using SerializeIgnore = MemoryPackIgnoreAttribute;
    using SerializeInclude = MemoryPackIncludeAttribute;
    
    /*
     * 序列化消息顺序: BeforeSerialize -> AfterSerialize -- Invoke--> SerializeSystem
     * 反序列化消息函数顺: BeginInit (possible not call) -> EndInit -> （first mount to scene） Deserialize System -- Then --> MountToSceneSystem
     */
    [MemoryPackable(GenerateType.NoGenerate)]
    public partial class Entity : DisposableObject, IPoolableObject
    {
        // Shared empty children or components view; their keys are entity IDs or component type hashes, respectively.
        private static readonly IReadOnlyDictionary<long, Entity> emptyEntityView =
            new ReadOnlyDictionary<long, Entity>(new SortedDictionary<long, Entity>());

#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public bool IsFromPool { get; set; }
        
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public bool IsInPool { get; set; }
        
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        protected bool IsComponent { get; private set; }

        /// <summary>
        /// 对象是否是反序列化出来的
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        protected bool IsSerialized { get; private set; }
        
        /// <summary>
        /// 对象是否挂载在场景上
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        protected bool IsMountedOnScene { get; private set; }

#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public bool IsDisposed => InstanceId == 0;
        
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnoreIfDefault]
        [MongoDB.Bson.Serialization.Attributes.BsonDefaultValue(0L)]
        [MongoDB.Bson.Serialization.Attributes.BsonElement]
        [MongoDB.Bson.Serialization.Attributes.BsonId]
#endif
        public long Id { get; set; }
        
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public long InstanceId { get; protected set; }
        
        protected  Entity()
        {
           
        }

        private static Entity Create(Type type, bool isFromPool)
        {
            Entity entity;
            if (isFromPool)
            {
                entity = (Entity)ObjectPool.Instance.Fetch(type);
            }
            else
            {
                entity = (Entity) Activator.CreateInstance(type);
            }

            entity.Id = 0;
            entity.InstanceId = 0;
            entity.IsSerialized = false;
            
            return entity;
        }

        #region Scene

        /// <summary>
        /// 挂载在哪个场景上
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        protected ILogicScene _logicScene;

#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public ILogicScene LogicScene
        {
            get
            {
                return _logicScene;
            }
            protected set
            {
                if (value == null)
                {
                    throw new Exception($"logicScene cant set null: {GetType().FullName}");
                }
                
                if (_logicScene == value)
                {
                    return;
                }
                
                var prevLogicScene = _logicScene;
                _logicScene = value;
                
                if (prevLogicScene == null)
                {
                    if (InstanceId == 0)
                    {
                        InstanceId = IdGenerator.Instance.GenerateInstanceId();
                    }

                    RegisterToSystem();
                }

                if (_children != null)
                {
                    foreach (var child in _children.Values)
                    {
                        if (child is not ILogicScene)
                        {
                            child.LogicScene = _logicScene;
                        }
                    }
                }

                if (_components != null)
                {
                    foreach (var component in _components.Values)
                    {
                        component.LogicScene = _logicScene;
                    }
                }

                bool isMountedOnScene = IsMountedOnScene;
                IsMountedOnScene = true;

                if (IsSerialized && !isMountedOnScene)
                {
                    GetEntitySystem().OnAfterDeserialize(this);
                }
                
                GetEntitySystem().OnMountToScene(this);
            }
        }


        #endregion

        #region Entity Tree
        /// <summary>
        /// key: Entity Id
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        protected SortedDictionary<long, Entity> _children;

#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        // Child entity ID -> child entity.
        private ReadOnlyDictionary<long, Entity> _readOnlyChildren;

        /// <summary>
        /// 孩子节点
        /// key: Entity Id
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public SortedDictionary<long, Entity> Children
        {
            get
            {
                if (_children == null)
                    _children = ObjectPool.Instance.Fetch<SortedDictionary<long, Entity>>();
                return _children;
            }
        }

        /// <summary>Gets a cached read-only view of this entity's child entities.</summary>
        /// <remarks>
        /// When there is no child storage, the shared empty view does not track later storage.
        /// Otherwise, the view tracks its backing dictionary. When that storage is released,
        /// the dictionary is cleared and the view stays attached to it, not to later storage,
        /// including after the entity is reused.
        /// In the current implementation, writing through <see cref="IDictionary{TKey,TValue}"/> as <c>IDictionary&lt;long, Entity&gt;</c> throws <see cref="NotSupportedException"/>. The public property remains <c>IReadOnlyDictionary&lt;long, Entity&gt;</c>.
        /// </remarks>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public IReadOnlyDictionary<long, Entity> ReadOnlyChildren
        {
            get
            {
                if (_children == null)
                {
                    return emptyEntityView;
                }

                return _readOnlyChildren ??= new ReadOnlyDictionary<long, Entity>(_children);
            }
        }

        /// <summary>
        /// 孩子节点数量
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public int ChildCount
        {
            get
            {
                if(_children == null)
                    return 0;
                return _children.Count;
            }
        }

        private void AddToChildren(Entity entity)
        {
            Children.Add(entity.Id, entity);
        }

        private void RemoveFromChildren(Entity entity)
        {
            if (_children == null)
            {
                return;
            }
            
            _children.Remove(entity.Id);
            if (_children.Count == 0)
            {
                // Exposed read-only views retain this empty dictionary, so it must not be recycled.
                if (_readOnlyChildren == null) ObjectPool.Instance.Recycle(_children);
                _readOnlyChildren = null;
                _children = null;
            }
        }

        public Entity AddChild(Entity entity)
        {
            entity.SetParent(this);
            return entity;
        }

        
        public Entity AddChild(Type type, bool isFromPool = false) 
        {
            Entity entity = Entity.Create(type, isFromPool);
            entity.Id = Bliss.Id.IdGenerator.Instance.GenerateId();
            entity.SetParent(this);
            GetEntitySystem().Awake(entity);
            return entity;
        }
        
        public Entity AddChildWithId(Type type, long id, bool isFromPool = false) 
        {
            Entity entity = Entity.Create(type, isFromPool);
            entity.Id = id;
            entity.SetParent(this);
            GetEntitySystem().Awake(entity);
            return entity;
        }
        
        public T AddChild<T>(bool isFromPool = false) where T : Entity
        {
            return (T)AddChild(typeof(T), isFromPool);
        }
        
        public T AddChild<T, TArg>(TArg arg, bool isFromPool = false) where T : Entity
        {
            T entity = (T)Entity.Create(typeof(T), isFromPool);
            entity.Id = Bliss.Id.IdGenerator.Instance.GenerateId();
            entity.SetParent(this);
            GetEntitySystem().Awake<TArg>(entity, arg);
            return entity;
        }
        
        public T AddChildWithId<T>(long id, bool isFromPool = false) where T : Entity
        {
            return (T)AddChildWithId(typeof(T), id, isFromPool);
        }
        
        public T AddChildWithId<T, TArg>(long id, TArg arg, bool isFromPool = false) where T : Entity
        {
            T entity = (T)Entity.Create(typeof(T), isFromPool);
            entity.Id = id;
            entity.SetParent(this);
            GetEntitySystem().Awake<TArg>(entity, arg);
            return entity;
        }

        /// <summary>
        /// 获取孩子节点
        /// </summary>
        /// <param name="id">Entity Id</param>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public T GetChild<T>(long id) where T : Entity
        {
            if (_children == null)
            {
                return null;
            }
            _children.TryGetValue(id, out Entity child);
            return child as T;
        }

        public void RemoveChild(long id)
        {
            if (IsDisposed || _children == null)
            {
                return;
            }

            if (!_children.TryGetValue(id, out Entity child))
            {
                return;
            }

            _children.Remove(id);
            child.Dispose();
        }
        
        /// <summary>
        /// 父亲节点
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        protected Entity _parent;

        /// <summary>Gets the parent. Use <see cref="SetParent"/> to change it.</summary>
        /// <exception cref="ArgumentNullException">The internal setter receives a null parent.</exception>
        /// <exception cref="ArgumentException">The internal setter receives this entity as the parent.</exception>
        /// <exception cref="InvalidOperationException">The internal setter encounters a disposed current or destination parent, a destination with no logic scene, a cycle detected during validation, or a LevelScene ownership change.</exception>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public Entity Parent
        {
            get
            {
                return _parent;
            }
            internal set
            {
                SetParent(value);
            }
        }

        /// <summary>Sets this entity's parent while enforcing tree and LevelScene migration constraints.</summary>
        /// <param name="parent">The non-null destination parent.</param>
        /// <exception cref="ArgumentNullException">The parent is null.</exception>
        /// <exception cref="ArgumentException">The parent is this entity.</exception>
        /// <exception cref="InvalidOperationException">The current or destination parent is disposed, the destination has no logic scene, a cycle is detected during validation, or LevelScene ownership would change.</exception>
        public void SetParent(Entity parent)
        {
            CheckParentValue(parent, nameof(parent));
            validateLevelSceneReparent(parent);

            if (_parent != null)
            {
                // parent相同，不设置
                if (_parent == parent)
                {
                    Log.Error($"重复设置了Parent: {GetType().FullName} parent: {_parent.GetType().FullName}");
                    return;
                }

                _parent.RemoveFromChildren(this);
            }

            _parent = parent;
            IsComponent = false;
            _parent.AddToChildren(this);

            if (this is ILogicScene logicScene)
            {
                LogicScene = logicScene;
            }
            else
            {
                LogicScene = _parent.LogicScene;
            }
        }

        internal void migrateLevelSceneParent(Entity destination)
        {
            CheckParentValue(destination, nameof(destination));
            if (IsComponent || _parent == null || this is ILogicScene ||
                destination.Children.ContainsKey(Id))
            {
                throw new InvalidOperationException("The gameplay subtree cannot be mounted at the destination.");
            }

            Entity previousParent = _parent;
            destination.AddToChildren(this);
            previousParent.RemoveFromChildren(this);
            _parent = destination;
            setMigratedLogicScene(destination.LogicScene);
        }

        private void setMigratedLogicScene(ILogicScene destination)
        {
            if (this is ILogicScene)
            {
                return;
            }

            _logicScene = destination;
            if (_children != null)
            {
                foreach (Entity child in _children.Values)
                {
                    child.setMigratedLogicScene(destination);
                }
            }

            if (_components != null)
            {
                foreach (Entity component in _components.Values)
                {
                    component.setMigratedLogicScene(destination);
                }
            }
        }
        #endregion

        #region Entity Component
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        protected SortedDictionary<long, Entity> _components;

#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        // Component keys added or removed by AddToComponents/RemoveFromComponents are GetLongHashCode(component.GetType()) -> component entity. GetLongHashCode(Type) is protected virtual and may be overridden by a derived Entity type. The public mutable Components dictionary does not constrain direct writes to this key expression.
        private ReadOnlyDictionary<long, Entity> _readOnlyComponents;

        /// <summary>
        /// Entity的组件
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public SortedDictionary<long, Entity> Components
        {
            get
            {
                if (_components == null)
                    _components = ObjectPool.Instance.Fetch<SortedDictionary<long, Entity>>();
                return _components;
            }
        }

        /// <summary>Gets a cached read-only view of this entity's components.</summary>
        /// <remarks>
        /// When there is no component storage, the shared empty view does not track later storage.
        /// Otherwise, the view tracks its backing dictionary. When that storage is released,
        /// the dictionary is cleared and the view stays attached to it, not to later storage,
        /// including after the entity is reused.
        /// In the current implementation, writing through <see cref="IDictionary{TKey,TValue}"/> as <c>IDictionary&lt;long, Entity&gt;</c> throws <see cref="NotSupportedException"/>. The public property remains <c>IReadOnlyDictionary&lt;long, Entity&gt;</c>.
        /// </remarks>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public IReadOnlyDictionary<long, Entity> ReadOnlyComponents
        {
            get
            {
                if (_components == null)
                {
                    return emptyEntityView;
                }

                return _readOnlyComponents ??= new ReadOnlyDictionary<long, Entity>(_components);
            }
        }

        /// <summary>
        /// 组件数量
        /// </summary>
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
#endif
        [SerializeIgnore]
        public int ComponentCount
        {
            get
            {
                if (_components == null)
                    return 0;
                return _components.Count;
            }
        }
        

        private void AddToComponents(Entity component)
        {
            Components.Add(GetLongHashCode(component.GetType()), component);
        }

        private void RemoveFromComponents(Entity component)
        {
            if (_components == null)
            {
                return;
            }
            
            _components.Remove(GetLongHashCode(component.GetType()));
            if (_components.Count == 0)
            {
                // Exposed read-only views retain this empty dictionary, so it must not be recycled.
                if (_readOnlyComponents == null) ObjectPool.Instance.Recycle(_components);
                _readOnlyComponents = null;
                _components = null;
            }
        }

        private void SetComponentParent(Entity value)
        {
            CheckParentValue(value, nameof(value));
            validateLevelSceneReparent(value);
            
            if (_parent != null)
            {
                // parent相同，不设置
                if (_parent == value)
                {
                    Log.Error($"重复设置了Parent: {GetType().FullName} parent: {_parent.GetType().FullName}");
                    return;
                }
                _parent.RemoveFromComponents(this);
            }
            
            _parent = value;
            IsComponent = true;
            _parent.AddToComponents(this);

            if (this is ILogicScene logicScene)
            {
                LogicScene = logicScene;
            }
            else
            {
                LogicScene = _parent.LogicScene;
            }
        }
        
        public Entity AddComponent(Entity component)
        {
            EarlyCheckDuplicateComponents(component.GetType());
            
            component.SetComponentParent(this);
            return component;
        }
        
        public Entity AddComponent(Type componentType, bool isFromPool = false)
        {
            EarlyCheckDuplicateComponents(componentType);
            
            Entity component = Create(componentType, isFromPool);
            component.Id = Id;
            component.SetComponentParent(this);
            GetEntitySystem().Awake(component);
            return component;
        }

        public TComponent AddComponent<TComponent>(bool isFromPool = false) where TComponent : Entity
        {
            Type componentType = typeof(TComponent);
            return (TComponent)AddComponent(componentType, isFromPool);
        }
        
        public TComponent AddComponent<TComponent, TParam>(TParam param, bool isFromPool = false) where TComponent : Entity
        {
            Type componentType = typeof(TComponent);
            EarlyCheckDuplicateComponents(componentType);
            
            Entity component = Create(componentType, isFromPool);
            component.Id = Id;
            component.SetComponentParent(this);
            GetEntitySystem().Awake<TParam>(component, param);
            return (TComponent)component;
        }

        public TComponent AddComponentWithId<TComponent>(int id, bool isFromPool = false) where TComponent : Entity
        {
            Type componentType = typeof(TComponent);
            EarlyCheckDuplicateComponents(componentType);
            
            Entity component = Create(componentType, isFromPool);
            component.Id = id;
            component.SetComponentParent(this);
            GetEntitySystem().Awake(component);
            return (TComponent)component;
        }
        
        public TComponent GetComponent<TComponent>() where TComponent : Entity
        {
            return (TComponent)GetComponent(typeof(TComponent));
        }

        public Entity GetComponent(Type componentType)
        {
            if (_components == null)
            {
                return null;
            } 
            
            if (!_components.TryGetValue(GetLongHashCode(componentType), out Entity component))
            {
                return null;
            }
            
            return component;
        }

        public void RemoveComponent<TComponent>() where TComponent : Entity
        {
            if (IsDisposed)
            {
                return;
            }

            if (_components == null)
            {
                return;
            }

            Type type = typeof (TComponent);
            
            if (!_components.TryGetValue(GetLongHashCode(type), out var component))
            {
                return;
            }

            RemoveFromComponents(component);
            component.Dispose();
        }

        private void EarlyCheckDuplicateComponents(Type componentType)
        {
            if (_components != null && _components.ContainsKey(GetLongHashCode(componentType)))
            {
                throw new Exception($"entity already has component: {componentType.FullName}");
            }
        }
        
        
        #endregion

        
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonElement("Children")]
        [MongoDB.Bson.Serialization.Attributes.BsonIgnoreIfNull]
#endif
        [SerializeInclude]
        private List<Entity> _childrenSerializer = null;
        
#if DOTNET
        [MongoDB.Bson.Serialization.Attributes.BsonElement("Cmps")]
        [MongoDB.Bson.Serialization.Attributes.BsonIgnoreIfNull]
#endif
        [SerializeInclude]
        private List<Entity> _componentSerializer = null;
        
        public override void BeforeSerialize()
        {
            base.BeforeSerialize();
            GetEntitySystem().OnBeforeSerialize(this);
            
            _componentSerializer?.Clear();
            if (_components != null && _components.Count > 0)
            {
                if (_componentSerializer == null)
                {
                    _componentSerializer = ObjectPool.Instance.Fetch<List<Entity>>();
                }
                foreach (Entity component in _components.Values)
                {
                    if (component is not ISerializableEntity)
                    {
                        continue;
                    }
                    component.BeforeSerialize();
                    _componentSerializer.Add(component);
                }
            }
            
            _childrenSerializer?.Clear();
            if (_children != null && _children.Count > 0)
            {
                if (_childrenSerializer == null)
                {
                    _childrenSerializer = ObjectPool.Instance.Fetch<List<Entity>>();
                }
                
                foreach (Entity child in _children.Values)
                {
                    if (child is not ISerializableEntity)
                    {
                        continue;
                    }
                    child.BeforeSerialize();
                    
                    _childrenSerializer.Add(child);
                }
            }
        }

        /// <summary>
        /// 清理序列化状态
        /// </summary>
        public override void AfterSerialize()
        {
            base.AfterSerialize();
            
            _componentSerializer?.Clear();
            if (_componentSerializer != null)
            {
                ObjectPool.Instance.Recycle(_componentSerializer);
            }
            _componentSerializer = null;
            if (_components != null && _components.Count > 0)
            {
                foreach (Entity component in _components.Values)
                {
                    component.AfterSerialize();   
                }
            }
            
            _childrenSerializer?.Clear();
            if (_childrenSerializer != null)
            {
                ObjectPool.Instance.Recycle(_childrenSerializer);
            }
            _childrenSerializer = null;
            if (_children != null && _children.Count > 0)
            {
                foreach (Entity child in _children.Values)
                {
                    child.AfterSerialize();   
                }
            }
            
        }
        
        /// <summary>
        /// AfterDeserialize
        /// 从Serializer集合中还原component和child集合，以及他们的父子关系
        /// 完成后清除Serializer集合
        /// </summary>
        public override void EndInit()
        {
            base.EndInit();
            IsSerialized = true;
            
            if (_componentSerializer != null && _componentSerializer.Count > 0)
            {
                foreach (Entity component in _componentSerializer)
                {
                    component.IsComponent = true;
                    component.IsSerialized = true;
                    AddToComponents(component);
                    component._parent = this;
                    component.EndInit();
                }
            }
            
            if (_childrenSerializer != null && _childrenSerializer.Count > 0)
            {
                foreach (Entity child in _childrenSerializer)
                {
                    child.IsComponent = false;
                    child.IsSerialized = true;
                    AddToChildren(child);
                    child._parent =  this;
                    child.EndInit();
                }
            }
            
            _componentSerializer?.Clear();
            _componentSerializer = null;
            
            _childrenSerializer?.Clear();
            _childrenSerializer = null;
        }
        
        protected virtual void RegisterToSystem()
        {
            this.LogicScene.Root.EntitySystem.RegisterSystem(this);
        }

        public override void Dispose()
        {
            if(IsDisposed)
            {
              return;  
            }

            InstanceId = 0;

            if (_children != null)
            {
                foreach (var child in _children.Values)
                {
                    child.Dispose();
                }

                _children.Clear();
                // Exposed read-only views retain this cleared dictionary, so it must not be recycled.
                if (_readOnlyChildren == null) ObjectPool.Instance.Recycle(_children);
                _readOnlyChildren = null;
                _children = null;
            }

            if (_components != null)
            {
                foreach (var component in _components.Values)
                {
                    component.Dispose();
                }

                _components.Clear();
                // Exposed read-only views retain this cleared dictionary, so it must not be recycled.
                if (_readOnlyComponents == null) ObjectPool.Instance.Recycle(_components);
                _readOnlyComponents = null;
                _components = null;
            }

            // 触发Destroy事件
            GetEntitySystem().Destroy(this);
            
            _logicScene = null;

            if (_parent != null && !_parent.IsDisposed)
            {
                if (IsComponent)
                {
                    _parent.RemoveFromComponents(this);
                }
                else
                {
                    _parent.RemoveFromChildren(this);
                }
            }

            _parent = null;
            base.Dispose();

            //重置运行时状态
            IsSerialized = false;
            IsMountedOnScene = false;
            
            ObjectPool.Instance.Recycle(this);
        }

        protected virtual long GetLongHashCode(Type type)
        {
            return type.TypeHandle.Value.ToInt64();
        }

        private void CheckParentValue(Entity value, string parameterName)
        {
            if (value == null)
            {
                throw new ArgumentNullException(parameterName, "The parent cannot be null.");
            }

            if (value == this)
            {
                throw new ArgumentException("An entity cannot be its own parent.", parameterName);
            }

            if (value.IsDisposed || _parent?.IsDisposed == true)
            {
                throw new InvalidOperationException("An entity cannot be reparented to or from a disposed parent.");
            }

            if ((_children != null && _children.Count > 0) || (_components != null && _components.Count > 0))
            {
                Entity current = value;
                Entity fast = value;
                while (current != null)
                {
                    if (ReferenceEquals(current, this))
                    {
                        throw new InvalidOperationException("An entity cannot be parented beneath its descendant.");
                    }

                    current = current.Parent;
                    fast = fast?.Parent?.Parent;
                    if (current != null && ReferenceEquals(current, fast))
                    {
                        throw new InvalidOperationException("The destination hierarchy contains a cycle.");
                    }
                }
            }

            // 严格限制parent必须要有domain,也就是说parent必须在数据树上面
            if (value.LogicScene == null)
            {
                throw new InvalidOperationException("The destination parent must belong to a logic scene.");
            }
        }

        private void validateLevelSceneReparent(Entity value)
        {
            if (_parent != null && !ReferenceEquals(_parent, value) &&
                ((this is ILogicScene && _logicScene?.SceneType == ELogicSceneType.Level) ||
                    (this is not ILogicScene && !ReferenceEquals(_logicScene, value.LogicScene) &&
                        (_logicScene?.SceneType == ELogicSceneType.Level ||
                            value.LogicScene.SceneType == ELogicSceneType.Level))))
            {
                throw new InvalidOperationException("Mounted entities must use gameplay subtree migration to change LevelScenes.");
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected EntitySystem GetEntitySystem()
        {
            return LogicScene.Root.EntitySystem;
        }
    }
}