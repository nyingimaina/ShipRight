import { useState, useEffect } from 'react';
import Link from 'next/link';
import ZestButton from 'jattac.libs.web.zest-button';
import { api } from '@/shared/ApiService';
import type { IPipelineResource, IPipelineStep } from '@/shared/types/IProject';
import styles from './Styles/StepPicker.module.css';
import moved from './PipelineSelector.moved.module.css';

interface Props {
  projectId: string;
  initialPipelineId?: string;
  onSelectPipeline: (pipeline: IPipelineResource) => void;
  onUseCustom: () => void;
  onCancel: () => void;
}

const STEP_ICONS: Record<string, string> = {
  Script: '📜',
  Build: '🐳',
  Push: '📤',
  Deploy: '🚀',
};

export default function PipelineSelector({ projectId, initialPipelineId, onSelectPipeline, onUseCustom, onCancel }: Props) {
  const [pipelines, setPipelines] = useState<IPipelineResource[]>([]);
  const [loading, setLoading] = useState(true);
  const [selectedId, setSelectedId] = useState<string | null>(initialPipelineId ?? null);

  useEffect(() => {
    api.get<IPipelineResource[]>(`/api/resources/pipelines?projectId=${projectId}`)
      .then(setPipelines)
      .catch(() => {})
      .finally(() => setLoading(false));
  }, [projectId]);

  const handleConfirm = () => {
    const pipeline = pipelines.find(p => p.id === selectedId);
    if (pipeline) {
      onSelectPipeline(pipeline);
    }
  };

  const getStepSummary = (steps: IPipelineStep[]) => {
    return steps.map(s => `${STEP_ICONS[s.type] || '?'} ${s.type}`).join(' → ');
  };

  return (
    <>
      <div className={styles.title}>Select Build Pipeline</div>

      {loading && (
        <div className={styles.list}>
          <div className={moved.s1}>Loading pipelines...</div>
        </div>
      )}

      {!loading && pipelines.length === 0 && (
        <div className={styles.list}>
          <div className={moved.s1}>
            No pipelines configured.{' '}
             <Link href="/pipelines" style={{ color: '#C9A84C' }}>Create one</Link> or use custom steps.
          </div>
        </div>
      )}

      {!loading && pipelines.length > 0 && (
        <div className={styles.list}>
          {pipelines.map(p => (
            <label key={p.id} className={[styles.row, moved.s2].filter(Boolean).join(' ')}>
              <div className={moved.s3}>
                <input
                  type="radio"
                  name="pipeline"
                  className={styles.checkbox}
                  checked={selectedId === p.id}
                  onChange={() => setSelectedId(p.id)}
                />
                <span className={styles.label}>{p.name}</span>
                <span className={moved.s4}>{p.scope}</span>
              </div>
              <div className={moved.s5}>
                {getStepSummary(p.steps)}
              </div>
            </label>
          ))}
        </div>
      )}

      <div className={styles.actions}>
        <ZestButton
          onClick={handleConfirm}
          disabled={!selectedId}
          zest={{ visualOptions: { variant: 'standard' }, semanticType: 'submit' }}
        >
          Use Pipeline
        </ZestButton>
        <ZestButton
          onClick={onUseCustom}
          zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}
        >
          Custom Steps
        </ZestButton>
        <ZestButton
          onClick={onCancel}
          zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}
        >
          Cancel
        </ZestButton>
      </div>
    </>
  );
}
